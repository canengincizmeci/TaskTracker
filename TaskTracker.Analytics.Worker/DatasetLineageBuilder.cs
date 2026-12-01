using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Core.DataAccess;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Analytics.Worker;

internal sealed record DatasetContractDescriptor(
    string DatasetContractVersion,
    int EventSchemaVersion,
    int? ProjectionSchemaVersion,
    string FeatureContract,
    int FeatureSchemaVersion,
    string? LabelContract,
    int? LabelSchemaVersion,
    string BuilderVersion,
    bool UsesPointInTimePrediction);

internal sealed record VerifiedTaskCheckpoint(
    int SourceTaskId,
    string TaskKey,
    KnowledgeCheckpoint Checkpoint,
    CheckpointEvent[] AuthorizedEvents,
    DatasetCanonicalHash.CanonicalSourceEvent[] CanonicalSourceEvents,
    string PayloadHash);

internal sealed record EvaluatedDatasetRow<TRow>(
    int SourceTaskId,
    Guid KnowledgeCheckpointId,
    string EventMembershipHash,
    string SubjectType,
    string SubjectKey,
    DateTime PredictionAtUtc,
    DatasetRowAnchorEvents AnchorEvents,
    IReadOnlyList<string> QualityFlags,
    string MissingnessStatus,
    DatasetRowEligibility Eligibility,
    TRow Row);

internal sealed record DatasetAdapterEvaluation<TRow>(
    int[] CandidateTaskIds,
    IReadOnlyList<EvaluatedDatasetRow<TRow>> Rows,
    DatasetQualitySummary QualitySummary,
    DatasetEligibilitySummary EligibilitySummary,
    bool HasUnpinnedTargetEvidence);

/// <summary>
/// Shared adapter contract enabling creation_delay_v1 today and temporal_features_v1 / process_projection_v1
/// dataset builders in future phases to plug into dataset_lineage_v1 without changing persistence or verification.
/// </summary>
internal interface IDatasetLineageAdapter<TRow>
{
    DatasetContractDescriptor Describe(string gitSha);

    Task<int[]> DiscoverCandidateTasksAsync(
        TaskTrackerDbContext source,
        CreationDelayScope scope,
        DateTime timestampUtc,
        CancellationToken ct);

    Task<DatasetAdapterEvaluation<TRow>> EvaluateAsync(
        TaskTrackerDbContext source,
        NpgsqlTransaction targetTx,
        CreationDelayScope scope,
        DateTime timestampUtc,
        IReadOnlyDictionary<int, VerifiedTaskCheckpoint> checkpointsByTask,
        ReadOnlyMemory<byte> key,
        bool restrictToCheckpointEvents,
        CancellationToken ct);
}

internal sealed class CreationDelayLineageAdapter(WorkerConnections connections) : IDatasetLineageAdapter<CreationDelayRow>
{
    private readonly SourceConsent consent = new(connections);

    private static readonly HashSet<string> MissingEvidenceReasonCodes = new(StringComparer.Ordinal)
    {
        "missing_initial_snapshot",
        "missing_initial_deadline",
        "invalid_analytics_provenance",
        "analytics_snapshot_missing",
        "inconsistent_initial_snapshot",
        "incomplete_or_inconsistent_snapshot_payload",
        "incomplete_or_inconsistent_lifecycle",
        "unverified_creation_command"
    };

    public DatasetContractDescriptor Describe(string gitSha) => new(
        DatasetContractVersion: CreationDelayLabels.Version,
        EventSchemaVersion: DatasetLineageVersions.EventSchemaVersion,
        ProjectionSchemaVersion: null,
        FeatureContract: DatasetLineageVersions.CreationDelayFeatureContract,
        FeatureSchemaVersion: DatasetLineageVersions.CreationDelayFeatureSchemaVersion,
        LabelContract: CreationDelayLabels.Policy,
        LabelSchemaVersion: DatasetLineageVersions.CreationDelayLabelSchemaVersion,
        BuilderVersion: DatasetLineageVersions.CreationDelayBuilderVersion(gitSha),
        UsesPointInTimePrediction: false);

    public async Task<int[]> DiscoverCandidateTasksAsync(
        TaskTrackerDbContext source,
        CreationDelayScope scope,
        DateTime cutoffUtc,
        CancellationToken ct)
    {
        var taskIds = await CreationDelayDataset.AuthorizedTasks(source, scope)
            .Where(t => t.CreatedAt <= cutoffUtc && t.DeletedAt == null)
            .OrderBy(t => t.Id)
            .Select(t => t.Id)
            .Take(CreationDelayDataset.MaxTasks + 1)
            .ToArrayAsync(ct);

        if (taskIds.Length > CreationDelayDataset.MaxTasks)
            throw new InvalidOperationException("Dataset has more than 250 candidate tasks. Select a narrower scope.");
        return taskIds;
    }

    public async Task<DatasetAdapterEvaluation<CreationDelayRow>> EvaluateAsync(
        TaskTrackerDbContext source,
        NpgsqlTransaction targetTx,
        CreationDelayScope scope,
        DateTime cutoffUtc,
        IReadOnlyDictionary<int, VerifiedTaskCheckpoint> checkpointsByTask,
        ReadOnlyMemory<byte> key,
        bool restrictToCheckpointEvents,
        CancellationToken ct)
    {
        var candidateTasks = await CreationDelayDataset.AuthorizedTasks(source, scope)
            .Where(t => t.CreatedAt <= cutoffUtc && t.DeletedAt == null)
            .OrderBy(t => t.Id)
            .Select(t => new
            {
                t.Id,
                t.CreatedAt,
                t.MlConsentGrantedAt,
                t.Status,
                HasLaterTransition = source.TaskActivities.Any(a =>
                    a.TaskRequestId == t.Id && a.CreatedAt > cutoffUtc && a.ToStatus.HasValue)
            })
            .Take(CreationDelayDataset.MaxTasks + 1)
            .ToArrayAsync(ct);

        if (candidateTasks.Length > CreationDelayDataset.MaxTasks)
            throw new InvalidOperationException("Dataset has more than 250 candidate tasks. Select a narrower scope.");

        var taskIds = candidateTasks.Select(t => t.Id).ToArray();
        var snapshots = taskIds.Length == 0
            ? []
            : await source.TaskPlanningSnapshots
                .Where(x => taskIds.Contains(x.TaskRequestId))
                .ToDictionaryAsync(x => x.TaskRequestId, ct);
        var history = taskIds.Length == 0
            ? Array.Empty<(int TaskId, CreationDelayActivity Proof)>().ToLookup(x => x.TaskId, x => x.Proof)
            : await CreationDelayDataset.ReadSourceHistoryAsync(source, taskIds, cutoffUtc, ct);
        var liveTarget = taskIds.Length == 0
            ? Array.Empty<(int TaskId, CreationDelayEvidence Evidence)>().ToLookup(x => x.TaskId, x => x.Evidence)
            : await ReadTargetEvidenceAsync(targetTx, taskIds, cutoffUtc, ct);

        var hasUnpinnedTargetEvidence = false;
        var rows = new List<EvaluatedDatasetRow<CreationDelayRow>>();
        var exclusions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var task in candidateTasks)
        {
            if (!checkpointsByTask.TryGetValue(task.Id, out var taskCheckpoint))
            {
                hasUnpinnedTargetEvidence = true;
                continue;
            }

            var pinnedIds = taskCheckpoint.AuthorizedEvents
                .Select(e => e.Event.Envelope.EventId)
                .ToHashSet();

            var liveTaskEvidence = liveTarget[task.Id].ToArray();
            if (!restrictToCheckpointEvents &&
                liveTaskEvidence.Any(e => e.HasTaskScope && e.HasMatchingReceipt && !pinnedIds.Contains(e.Event.EventId)))
            {
                hasUnpinnedTargetEvidence = true;
            }

            var effectiveEvidence = restrictToCheckpointEvents
                ? liveTaskEvidence.Where(e => pinnedIds.Contains(e.Event.EventId)).ToArray()
                : liveTaskEvidence;

            var taskKey = DatasetCanonicalHash.SignId(key.Span, "task", task.Id);
            var evaluation = CreationDelayLabels.Evaluate(
                task.Id,
                taskKey,
                task.CreatedAt,
                cutoffUtc,
                snapshots.GetValueOrDefault(task.Id),
                history[task.Id].ToArray(),
                effectiveEvidence);

            if (evaluation.Example is not { } example)
            {
                Increment(exclusions, evaluation.Reason!);
                continue;
            }

            if (task.Status != TaskStatus.Completed && !task.HasLaterTransition)
            {
                Increment(exclusions, "incomplete_or_inconsistent_lifecycle");
                continue;
            }

            if (example.Events.Any(e => !pinnedIds.Contains(e.Envelope.EventId)))
            {
                var verdicts = await consent.EvaluateBatchAsync(source, example.Events, ct, prefetchParticipants: true);
                if (verdicts.Any(v => v.Verdict != ConsentVerdict.Authorized))
                {
                    Increment(exclusions, "analytics_consent_epoch_ineligible");
                    continue;
                }

                hasUnpinnedTargetEvidence = true;
                Increment(exclusions, "invalid_analytics_provenance");
                continue;
            }

            Increment(outcomes, example.Row.OutcomeKind);
            rows.Add(new EvaluatedDatasetRow<CreationDelayRow>(
                SourceTaskId: task.Id,
                KnowledgeCheckpointId: taskCheckpoint.Checkpoint.CheckpointId,
                EventMembershipHash: taskCheckpoint.Checkpoint.EventSetSha256,
                SubjectType: "task",
                SubjectKey: example.Row.TaskKey,
                PredictionAtUtc: example.Row.PredictionAtUtc,
                AnchorEvents: new(example.Row.SnapshotEventId, example.CreationId, example.CompletionId),
                QualityFlags: [],
                MissingnessStatus: "complete",
                Eligibility: new(CreationDelayLabels.Policy, true, "verified_single_episode_completed"),
                Row: example.Row));
        }

        var missingCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var missingTotal = 0;
        foreach (var pair in exclusions)
        {
            if (MissingEvidenceReasonCodes.Contains(pair.Key))
            {
                missingCounts[pair.Key] = pair.Value;
                missingTotal += pair.Value;
            }
        }

        var qualityFlagCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var flag in rows.SelectMany(r => r.QualityFlags))
            Increment(qualityFlagCounts, flag);

        var totalExcluded = exclusions.Values.Sum();
        var qualitySummary = new DatasetQualitySummary(
            EvaluatedSubjectCount: candidateTasks.Length,
            CompleteRowCount: rows.Count(r => r.MissingnessStatus == "complete"),
            MissingEvidenceExcludeCount: missingTotal,
            MissingEvidenceCounts: missingCounts,
            RowQualityFlagCounts: qualityFlagCounts);

        var eligibilitySummary = new DatasetEligibilitySummary(
            EligibilityPolicy: CreationDelayLabels.Policy,
            EvaluatedCount: candidateTasks.Length,
            EligibleCount: rows.Count,
            ExcludedCount: totalExcluded,
            OutcomeCounts: outcomes,
            ExclusionCounts: exclusions);

        return new(taskIds, rows, qualitySummary, eligibilitySummary, hasUnpinnedTargetEvidence);
    }

    private static async Task<ILookup<int, CreationDelayEvidence>> ReadTargetEvidenceAsync(
        NpgsqlTransaction tx,
        int[] ids,
        DateTime cutoffUtc,
        CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT e.source_task_id, e.source_sequence_no, e.event_id, e.event_type, e.schema_version,
                e.aggregate_type, e.aggregate_id, e.occurred_at_utc, e.correlation_id, e.causation_id,
                e.source_type, e.source_key, e.payload::text,
                EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
                    AND o.object_type = 'task' AND o.object_id = e.source_task_id AND o.qualifier = 'scope'),
                r.disposition = 'delivered' AND r.source_sequence_no = e.source_sequence_no
            FROM analytics.events e JOIN analytics.event_receipts r USING (event_id)
            WHERE e.source_task_id = ANY(@ids) AND e.occurred_at_utc <= @cutoff AND
                (e.event_type = ANY(@types) OR
                    (e.source_type = 'TaskActivities' AND e.payload ->> 'toStatus' IS NOT NULL))
            LIMIT @limit
            """, tx.Connection, tx);
        command.Parameters.AddWithValue("ids", ids);
        command.Parameters.AddWithValue("cutoff", cutoffUtc);
        command.Parameters.AddWithValue("types", CreationDelayLabels.LifecycleTypes
            .Select(t => "task.activity." + t)
            .Prepend("task.plan.snapshot")
            .ToArray());
        command.Parameters.AddWithValue("limit", CreationDelayDataset.MaxEvents + 1);

        var rows = new List<(int TaskId, CreationDelayEvidence Evidence)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var envelope = new ClaimedEvent(
                reader.GetInt64(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4),
                reader.GetString(5), reader.GetInt32(6), reader.GetDateTime(7), reader.GetGuid(8), reader.GetGuid(9),
                reader.GetString(10), reader.GetString(11), reader.GetString(12), Guid.Empty, Guid.Empty, 0);
            rows.Add((reader.GetInt32(0), new(envelope, reader.GetBoolean(13), reader.GetBoolean(14))));
        }
        if (rows.Count > CreationDelayDataset.MaxEvents)
            throw new InvalidOperationException("Dataset Analytics history exceeded its event limit.");
        return rows.ToLookup(x => x.TaskId, x => x.Evidence);
    }

    private static void Increment(SortedDictionary<string, int> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;
}
