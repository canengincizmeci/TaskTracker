using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;

namespace TaskTracker.Analytics.Worker;

public sealed class DatasetLineageStore
{
    public static readonly ActivitySource Diagnostics = new("TaskTracker.Analytics.DatasetLineage");

    private readonly WorkerConnections connections;
    private readonly KnowledgeCheckpointStore checkpoints;
    private readonly SourceConsent consent;
    private readonly byte[] key;
    private readonly string gitSha;
    private readonly Dictionary<string, object> adapters;

    public DatasetLineageStore(WorkerConnections connections, byte[] key, string gitSha)
    {
        if (key.Length < 32)
            throw new ArgumentException("The dataset key requires at least 32 bytes.", nameof(key));
        if (gitSha.Length != 40 || !gitSha.All(char.IsAsciiHexDigit))
            throw new ArgumentException("A full Git SHA is required.", nameof(gitSha));

        this.connections = connections;
        checkpoints = new(connections);
        consent = new(connections);
        this.key = key.ToArray();
        this.gitSha = gitSha.ToLowerInvariant();
        adapters = new(StringComparer.Ordinal)
        {
            [CreationDelayLabels.Version] = new CreationDelayLineageAdapter(connections)
        };
    }

    public Task<DatasetLineageEnvelope> BuildCreationDelayAsync(
        CreationDelayScope scope,
        DateTime? labelCutoffAtUtc = null,
        Guid? existingCheckpointId = null,
        CancellationToken ct = default) =>
        BuildAsync<CreationDelayRow>(CreationDelayLabels.Version, scope, labelCutoffAtUtc, existingCheckpointId, ct);

    public async Task<DatasetLineageEnvelope> BuildAsync<TRow>(
        string datasetContractVersion,
        CreationDelayScope scope,
        DateTime? timestampUtc = null,
        Guid? existingCheckpointId = null,
        CancellationToken ct = default)
    {
        ValidateScopeFormat(scope);
        if (!adapters.TryGetValue(datasetContractVersion, out var boxed) || boxed is not IDatasetLineageAdapter<TRow> adapter)
            throw new ArgumentException($"Unsupported dataset contract version: {datasetContractVersion}.", nameof(datasetContractVersion));

        var descriptor = adapter.Describe(gitSha);
        if (existingCheckpointId.HasValue)
        {
            if (existingCheckpointId.Value == Guid.Empty)
                throw new ArgumentException("A non-empty checkpoint ID is required.", nameof(existingCheckpointId));
            if (!scope.TaskId.HasValue)
                throw new ArgumentException("A task-scoped dataset build is required when binding an existing checkpoint.", nameof(scope));
        }

        if (timestampUtc.HasValue)
        {
            DatasetCanonicalHash.EnsureUtcMicroseconds(timestampUtc.Value);
            if (!descriptor.UsesPointInTimePrediction && timestampUtc.Value > DateTime.UtcNow)
                throw new ArgumentException("Positive identifiers and a nonfuture UTC cutoff at microsecond precision are required.", nameof(timestampUtc));
        }
        else if (!existingCheckpointId.HasValue)
        {
            throw new ArgumentException("Provide a UTC timestamp or an existing knowledge checkpoint ID.", nameof(timestampUtc));
        }

        using var buildSpan = Diagnostics.StartActivity("dataset_lineage_build");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;

        int[] initialTaskIds = scope.TaskId is int singleTask
            ? [singleTask]
            : await PreDiscoverTasksAsync(adapter, scope, timestampUtc!.Value, token);

        await using var source = DatasetSourceAccess.CreateSourceContext(connections);
        await using var sourceTx = await source.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await source.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", token);
        await DatasetSourceAccess.LockSourceScopeAsync(source, scope, initialTaskIds, token);
        await DatasetSourceAccess.VerifyRequesterAsync(source, scope, token);
        if (scope.TaskId is int explicitTaskId &&
            (await InspectTaskAuthorizationStateAsync(source, scope, explicitTaskId, token)).Status != DatasetVerificationStatus.Verified)
            throw new InvalidOperationException("The dataset task is unavailable in this scope.");

        await using var targetConn = await connections.Target.OpenConnectionAsync(token);
        await using var targetTx = await targetConn.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await using (var lockTimeout = new NpgsqlCommand("SET LOCAL lock_timeout = '2s'", targetConn, targetTx))
            await lockTimeout.ExecuteNonQueryAsync(token);

        DateTime effectiveTimestampUtc;
        Dictionary<int, VerifiedTaskCheckpoint> checkpointsByTask;

        if (existingCheckpointId is Guid pinnedCheckpointId)
        {
            var taskId = scope.TaskId!.Value;
            await LockTargetTasksAsync(targetTx, [taskId], token);
            var verified = await VerifyExistingCheckpointForBuildAsync(source, targetTx, scope, taskId, pinnedCheckpointId, token);
            effectiveTimestampUtc = timestampUtc ?? verified.Checkpoint.KnowledgeCutoffUtc;
            if (!descriptor.UsesPointInTimePrediction)
            {
                if (effectiveTimestampUtc > verified.Checkpoint.KnowledgeCutoffUtc || effectiveTimestampUtc > DateTime.UtcNow)
                    throw new ArgumentException("Label cutoff cannot exceed the bound checkpoint knowledge cutoff or current UTC time.");
            }
            else if (effectiveTimestampUtc < verified.Checkpoint.KnowledgeCutoffUtc)
            {
                throw new ArgumentException("Prediction time precedes the checkpoint. Use a checkpoint observed by that time.");
            }
            checkpointsByTask = new Dictionary<int, VerifiedTaskCheckpoint> { [taskId] = verified };
        }
        else
        {
            effectiveTimestampUtc = timestampUtc!.Value;
            var candidateIds = await adapter.DiscoverCandidateTasksAsync(source, scope, effectiveTimestampUtc, token);
            // A new candidate may belong to a workspace we never locked. Retry with a
            // fresh discovery rather than widening the source lock set after task locks.
            if (candidateIds.Except(initialTaskIds).Any())
                throw new InvalidOperationException("The dataset scope changed during build. Retry the build.");

            await LockTargetTasksAsync(targetTx, candidateIds, token);
            checkpointsByTask = await CaptureCheckpointsForTasksAsync(source, targetTx, scope, candidateIds, token);
        }

        DatasetAdapterEvaluation<TRow> evaluation;
        using (Diagnostics.StartActivity("dataset_evaluation"))
        {
            evaluation = await adapter.EvaluateAsync(
                source,
                targetTx,
                scope,
                effectiveTimestampUtc,
                checkpointsByTask,
                key,
                token);
        }
        if (evaluation.HasUnpinnedTargetEvidence)
            throw new InvalidOperationException("The dataset has unpinned evidence. Capture a fresh checkpoint and retry.");

        var orderedCheckpoints = checkpointsByTask.Values
            .OrderBy(c => c.TaskKey, StringComparer.Ordinal)
            .ToArray();

        string sourceEventMembershipHash;
        string sourcePayloadHash;
        string datasetContentHash;
        (DatasetCanonicalHash.CanonicalRowDescriptor<TRow> Descriptor, string RowHash)[] orderedCanonicalRows;

        var predictionAtUtc = descriptor.UsesPointInTimePrediction ? (DateTime?)effectiveTimestampUtc : null;
        var labelCutoffAtUtc = descriptor.UsesPointInTimePrediction ? null : (DateTime?)effectiveTimestampUtc;

        using (Diagnostics.StartActivity("canonical_hashing"))
        {
            sourceEventMembershipHash = orderedCheckpoints.Length == 1
                ? orderedCheckpoints[0].Checkpoint.EventSetSha256
                : DatasetCanonicalHash.ComputeEventMembershipHash(
                    orderedCheckpoints.SelectMany(c => c.AuthorizedEvents.Select(e => e.Event.Envelope.EventId)));

            sourcePayloadHash = orderedCheckpoints.Length == 1
                ? orderedCheckpoints[0].PayloadHash
                : DatasetCanonicalHash.ComputeSourcePayloadHash(
                    orderedCheckpoints.SelectMany(c => c.CanonicalSourceEvents));

            var hashParams = new DatasetCanonicalHash.ContentHashParameters(
                DatasetContractVersion: descriptor.DatasetContractVersion,
                EventSchemaVersion: descriptor.EventSchemaVersion,
                ProjectionSchemaVersion: descriptor.ProjectionSchemaVersion,
                FeatureContract: descriptor.FeatureContract,
                FeatureSchemaVersion: descriptor.FeatureSchemaVersion,
                LabelContract: descriptor.LabelContract,
                LabelSchemaVersion: descriptor.LabelSchemaVersion,
                PredictionAtUtc: predictionAtUtc,
                LabelCutoffAtUtc: labelCutoffAtUtc);

            var descriptors = evaluation.Rows
                .Select(r => new DatasetCanonicalHash.CanonicalRowDescriptor<TRow>(
                    r.SubjectType, r.SubjectKey, r.PredictionAtUtc, r.Row))
                .ToArray();

            (datasetContentHash, orderedCanonicalRows) = DatasetCanonicalHash.ComputeDatasetContentHash(hashParams, descriptors);
        }

        var evaluatedByCompositeKey = evaluation.Rows.ToDictionary(
            r => (r.SubjectType, r.SubjectKey, r.PredictionAtUtc.Ticks),
            r => r);

        var rowProvenance = new List<DatasetRowProvenance>(orderedCanonicalRows.Length);
        var internalRows = new List<(EvaluatedDatasetRow<TRow> Source, DatasetRowProvenance Provenance)>(orderedCanonicalRows.Length);
        for (var index = 0; index < orderedCanonicalRows.Length; index++)
        {
            var (canonical, rowHash) = orderedCanonicalRows[index];
            var sourceRow = evaluatedByCompositeKey[(canonical.SubjectType, canonical.SubjectKey, canonical.PredictionAtUtc.Ticks)];
            var prov = new DatasetRowProvenance(
                RowIndex: index,
                SubjectType: sourceRow.SubjectType,
                SubjectKey: sourceRow.SubjectKey,
                KnowledgeCheckpointId: sourceRow.KnowledgeCheckpointId,
                EventMembershipHash: sourceRow.EventMembershipHash,
                AnchorEvents: sourceRow.AnchorEvents,
                PredictionAtUtc: sourceRow.PredictionAtUtc,
                FeatureContract: descriptor.FeatureContract,
                FeatureSchemaVersion: descriptor.FeatureSchemaVersion,
                LabelContract: descriptor.LabelContract,
                LabelSchemaVersion: descriptor.LabelSchemaVersion,
                QualityFlags: sourceRow.QualityFlags,
                MissingnessStatus: sourceRow.MissingnessStatus,
                Eligibility: sourceRow.Eligibility,
                RowContentHash: rowHash);
            rowProvenance.Add(prov);
            internalRows.Add((sourceRow, prov));
        }

        var checkpointProvenance = orderedCheckpoints
            .Select(c => new DatasetCheckpointProvenance(
                KnowledgeCheckpointId: c.Checkpoint.CheckpointId,
                TaskKey: c.TaskKey,
                KnowledgeCutoffUtc: c.Checkpoint.KnowledgeCutoffUtc,
                ConsentEpoch: c.Checkpoint.ConsentEpochSha256,
                EventCount: c.Checkpoint.EventCount,
                EventMembershipHash: c.Checkpoint.EventSetSha256,
                PayloadHash: c.PayloadHash))
            .ToArray();

        var sourceScope = DatasetCanonicalHash.BuildScope(key, scope);
        var consentEpoch = DatasetCanonicalHash.ComputeConsentEpoch(
            key,
            sourceScope.ScopeHash,
            orderedCheckpoints.Select(c => c.Checkpoint.ConsentEpochSha256).ToArray());

        var singleCheckpointId = orderedCheckpoints.Length == 1
            ? (Guid?)orderedCheckpoints[0].Checkpoint.CheckpointId
            : null;
        var sourceEventCount = orderedCheckpoints.Sum(c => c.Checkpoint.EventCount);
        var datasetBuildId = Guid.NewGuid();
        var createdAtUtc = await ReadTargetClockUtcAsync(targetTx, token);

        var manifest = new DatasetLineageManifest(
            LineageContract: DatasetLineageVersions.Contract,
            LineageSchemaVersion: DatasetLineageVersions.SchemaVersion,
            HashSpecVersion: DatasetLineageVersions.HashSpec,
            DatasetBuildId: datasetBuildId,
            DatasetContractVersion: descriptor.DatasetContractVersion,
            CreatedAtUtc: createdAtUtc,
            KnowledgeCheckpointId: singleCheckpointId,
            PredictionAtUtc: predictionAtUtc,
            LabelCutoffAtUtc: labelCutoffAtUtc,
            SourceScope: sourceScope,
            ConsentEpoch: consentEpoch,
            EventSchemaVersion: descriptor.EventSchemaVersion,
            ProjectionSchemaVersion: descriptor.ProjectionSchemaVersion,
            FeatureContract: descriptor.FeatureContract,
            FeatureSchemaVersion: descriptor.FeatureSchemaVersion,
            LabelContract: descriptor.LabelContract,
            LabelSchemaVersion: descriptor.LabelSchemaVersion,
            BuilderVersion: descriptor.BuilderVersion,
            SourceEventCount: sourceEventCount,
            SourceEventMembershipHash: sourceEventMembershipHash,
            SourcePayloadHash: sourcePayloadHash,
            RowCount: rowProvenance.Count,
            DatasetContentHash: datasetContentHash,
            QualitySummary: evaluation.QualitySummary,
            EligibilitySummary: evaluation.EligibilitySummary,
            Checkpoints: checkpointProvenance,
            RowProvenance: rowProvenance);

        var signature = DatasetCanonicalHash.SignManifest(key, manifest);
        using (Diagnostics.StartActivity("persist_lineage"))
        {
            await InsertLineageBuildAsync(targetTx, scope, manifest, signature, orderedCheckpoints, internalRows, token);
        }

        await targetTx.CommitAsync(token);
        await sourceTx.CommitAsync(token);

        return new DatasetLineageEnvelope(
            DatasetBuildId: manifest.DatasetBuildId,
            DatasetContractVersion: manifest.DatasetContractVersion,
            LineageSchemaVersion: manifest.LineageSchemaVersion,
            KnowledgeCheckpointId: manifest.KnowledgeCheckpointId,
            DatasetContentHash: manifest.DatasetContentHash,
            RowCount: manifest.RowCount,
            VerificationStatus: DatasetVerificationStatus.Verified,
            InvalidationReason: null,
            Manifest: manifest,
            Signature: signature);
    }

    public async Task<DatasetLineageVerificationResult> VerifyAsync(
        CreationDelayScope scope,
        Guid? datasetBuildId = null,
        DatasetLineageEnvelope? providedEnvelope = null,
        CancellationToken ct = default)
    {
        ValidateScopeFormat(scope);
        var resolvedId = datasetBuildId ?? providedEnvelope?.DatasetBuildId ?? providedEnvelope?.Manifest?.DatasetBuildId
            ?? throw new ArgumentException("Provide a dataset build ID or a lineage envelope.");
        if (resolvedId == Guid.Empty)
            throw new ArgumentException("A non-empty dataset build ID is required.", nameof(datasetBuildId));

        if (providedEnvelope is not null &&
            (providedEnvelope.Manifest is null ||
             providedEnvelope.DatasetBuildId != providedEnvelope.Manifest.DatasetBuildId ||
             providedEnvelope.DatasetBuildId != resolvedId))
        {
            return FailResult(resolvedId, null, null,
                null, null, DatasetVerificationStatus.Invalidated, "manifest_tampered",
                new(null, null, null, null, null, null, null, null, null, null));
        }

        var outcome = await ExecuteVerificationAndReconstructionAsync<CreationDelayRow>(
            scope, resolvedId, providedEnvelope, includeRows: false, ct);
        return WithoutUnverifiedEvidence(outcome.Verification);
    }

    public async Task<DatasetLineageReadResult<CreationDelayRow>> ReadCreationDelayAsync(
        CreationDelayScope scope,
        Guid? datasetBuildId = null,
        DatasetLineageEnvelope? providedEnvelope = null,
        CancellationToken ct = default)
    {
        ValidateScopeFormat(scope);
        var resolvedId = datasetBuildId ?? providedEnvelope?.DatasetBuildId ?? providedEnvelope?.Manifest?.DatasetBuildId
            ?? throw new ArgumentException("Provide a dataset build ID or a lineage envelope.");
        if (resolvedId == Guid.Empty)
            throw new ArgumentException("A non-empty dataset build ID is required.", nameof(datasetBuildId));

        if (providedEnvelope is not null &&
            (providedEnvelope.Manifest is null ||
             providedEnvelope.DatasetBuildId != providedEnvelope.Manifest.DatasetBuildId ||
             providedEnvelope.DatasetBuildId != resolvedId))
        {
            var invalid = FailResult(resolvedId, null, null,
                null, null, DatasetVerificationStatus.Invalidated, "manifest_tampered",
                new(null, null, null, null, null, null, null, null, null, null));
            throw new DatasetLineageException(invalid, "The dataset lineage manifest is invalid or tampered.");
        }

        var outcome = await ExecuteVerificationAndReconstructionAsync<CreationDelayRow>(
            scope, resolvedId, providedEnvelope, includeRows: true, ct);

        if (!outcome.Verification.IsVerified || outcome.Manifest is null || outcome.Rows is null)
        {
            throw new DatasetLineageException(
                WithoutUnverifiedEvidence(outcome.Verification),
                $"Dataset build {resolvedId} cannot be read ({outcome.Verification.VerificationStatus}: {outcome.Verification.InvalidationReason}).");
        }

        return new DatasetLineageReadResult<CreationDelayRow>(
            DatasetBuildId: outcome.Manifest.DatasetBuildId,
            DatasetContractVersion: outcome.Manifest.DatasetContractVersion,
            LineageSchemaVersion: outcome.Manifest.LineageSchemaVersion,
            KnowledgeCheckpointId: outcome.Manifest.KnowledgeCheckpointId,
            DatasetContentHash: outcome.Manifest.DatasetContentHash,
            RowCount: outcome.Rows.Count,
            VerificationStatus: DatasetVerificationStatus.Verified,
            InvalidationReason: null,
            Manifest: outcome.Manifest,
            Rows: outcome.Rows);
    }

    private async Task<(DatasetLineageVerificationResult Verification, DatasetLineageManifest? Manifest, IReadOnlyList<TRow>? Rows)>
        ExecuteVerificationAndReconstructionAsync<TRow>(
            CreationDelayScope scope,
            Guid datasetBuildId,
            DatasetLineageEnvelope? providedEnvelope,
            bool includeRows,
            CancellationToken ct)
    {
        using var verifySpan = Diagnostics.StartActivity("dataset_lineage_verify");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;

        try
        {
            // Check provided envelope version compatibility first if supplied.
            if (providedEnvelope?.Manifest is { } envManifest)
            {
                var envVersionCheck = CheckManifestVersions(envManifest);
                if (envVersionCheck is not null)
                {
                    return (FailResult(
                        datasetBuildId,
                        envManifest.DatasetContractVersion,
                        envManifest.KnowledgeCheckpointId,
                        null,
                        null,
                        DatasetVerificationStatus.VersionUnsupported,
                        envVersionCheck.Value.Reason,
                        new(
                            ManifestVersionsValid: envVersionCheck.Value.ManifestVersionsValid,
                            CheckpointValid: null,
                            ConsentAndScopeValid: null,
                            SourceEventMembershipValid: null,
                            EventMembershipHashValid: null,
                            SourcePayloadHashValid: null,
                            BuilderAndFeatureVersionsValid: envVersionCheck.Value.BuilderAndFeatureValid,
                            DatasetContentHashValid: null,
                            RowCountValid: null,
                            SummariesValid: null)), null, null);
                }
            }

            await using var source = DatasetSourceAccess.CreateSourceContext(connections);
            await using var sourceTx = await source.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await source.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", token);

            // Lock requester and workspace first to verify caller access before exposing any metadata.
            await source.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT "Id" FROM "Users" WHERE "Id" = {scope.RequesterUserId} FOR SHARE
                """, token);
            if (scope.WorkspaceId is int reqWsId)
            {
                await source.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT "Id" FROM "Workspaces" WHERE "Id" = {reqWsId} FOR SHARE
                    """, token);
            }

            if (!await HasRequesterAccessAsync(source, scope, token))
            {
                return (FailResult(
                    datasetBuildId,
                    null,
                    null,
                    null,
                    null,
                    DatasetVerificationStatus.Invalidated,
                    scope.WorkspaceId.HasValue ? "workspace_access_lost" : "requester_access_denied",
                    new(null, null, ConsentAndScopeValid: false, null, null, null, null, null, null, null)), null, null);
            }

            await using var targetConn = await connections.Target.OpenConnectionAsync(token);
            await using var targetTx = await targetConn.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

            var persistedLookup = await ReadPersistedBuildAsync(targetTx, scope, datasetBuildId, token);
            if (persistedLookup.Status == PersistedLookupStatus.NotFound)
            {
                return (FailResult(
                    datasetBuildId,
                    null,
                    null,
                    null,
                    null,
                    DatasetVerificationStatus.SourceUnavailable,
                    "build_not_found",
                    new(null, null, true, null, null, null, null, null, null, null)), null, null);
            }

            if (persistedLookup.Status == PersistedLookupStatus.ScopeMismatch)
            {
                // Never leak another user/workspace/task's row_count, content_hash, or checkpoint metadata.
                return (FailResult(
                    datasetBuildId,
                    null,
                    null,
                    null,
                    null,
                    DatasetVerificationStatus.Invalidated,
                    "scope_access_denied",
                    new(null, null, ConsentAndScopeValid: false, null, null, null, null, null, null, null)), null, null);
            }

            var persisted = persistedLookup.Record!;
            var manifest = persisted.ReconstructedManifest;

            // Step 1 & 7: Version checks on persisted manifest.
            var versionCheck = CheckManifestVersions(manifest);
            if (versionCheck is not null)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.VersionUnsupported,
                    versionCheck.Value.Reason,
                    new(
                        ManifestVersionsValid: versionCheck.Value.ManifestVersionsValid,
                        CheckpointValid: null,
                        ConsentAndScopeValid: null,
                        SourceEventMembershipValid: null,
                        EventMembershipHashValid: null,
                        SourcePayloadHashValid: null,
                        BuilderAndFeatureVersionsValid: versionCheck.Value.BuilderAndFeatureValid,
                        DatasetContentHashValid: null,
                        RowCountValid: null,
                        SummariesValid: null)), null, null);
            }

            // Check if a linked knowledge_checkpoint row was deleted (cascaded from dataset_lineage_checkpoints).
            if (persisted.LinkedCheckpoints.Length != persisted.ExpectedCheckpointCount)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.SourceUnavailable,
                    "checkpoint_missing",
                    new(
                        ManifestVersionsValid: true,
                        CheckpointValid: false,
                        ConsentAndScopeValid: null,
                        SourceEventMembershipValid: false,
                        EventMembershipHashValid: false,
                        SourcePayloadHashValid: null,
                        BuilderAndFeatureVersionsValid: true,
                        DatasetContentHashValid: null,
                        RowCountValid: null,
                        SummariesValid: null)), null, null);
            }

            // Integrity check: verify stored HMAC signature and (if stdin envelope supplied) exact equality with persisted record.
            var expectedScope = DatasetCanonicalHash.BuildScope(key, scope);
            if (manifest.SourceScope != expectedScope ||
                !DatasetCanonicalHash.VerifyManifestSignature(key, manifest, persisted.Signature))
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    null,
                    null,
                    DatasetVerificationStatus.Invalidated,
                    "manifest_tampered",
                    new(
                        ManifestVersionsValid: true,
                        CheckpointValid: null,
                        ConsentAndScopeValid: false,
                        SourceEventMembershipValid: null,
                        EventMembershipHashValid: null,
                        SourcePayloadHashValid: null,
                        BuilderAndFeatureVersionsValid: true,
                        DatasetContentHashValid: null,
                        RowCountValid: null,
                        SummariesValid: null)), null, null);
            }

            var linksById = persisted.LinkedCheckpoints.ToDictionary(c => c.CheckpointId);
            if (persisted.LinkedCheckpoints.Any(c => c.TaskKey != DatasetCanonicalHash.SignId(key, "task", c.SourceTaskId)) ||
                persisted.Rows.Any(r => !linksById.TryGetValue(r.Provenance.KnowledgeCheckpointId, out var link) ||
                    r.SourceTaskId != link.SourceTaskId))
            {
                return (FailResult(datasetBuildId, null, null, null, null, DatasetVerificationStatus.ContentMismatch,
                    "row_provenance_mismatch", new(true, false, null, null, null, null, true, null, null, null)), null, null);
            }

            if (providedEnvelope is not null)
            {
                if (!DatasetCanonicalHash.VerifyManifestSignature(key, providedEnvelope.Manifest, providedEnvelope.Signature) ||
                    providedEnvelope.DatasetContractVersion != providedEnvelope.Manifest.DatasetContractVersion ||
                    providedEnvelope.LineageSchemaVersion != providedEnvelope.Manifest.LineageSchemaVersion ||
                    providedEnvelope.KnowledgeCheckpointId != providedEnvelope.Manifest.KnowledgeCheckpointId ||
                    providedEnvelope.RowCount != providedEnvelope.Manifest.RowCount ||
                    providedEnvelope.DatasetContentHash != providedEnvelope.Manifest.DatasetContentHash)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        null,
                        null,
                        DatasetVerificationStatus.Invalidated,
                        "manifest_tampered",
                        new(
                            ManifestVersionsValid: true,
                            CheckpointValid: null,
                            ConsentAndScopeValid: false,
                            SourceEventMembershipValid: null,
                            EventMembershipHashValid: null,
                            SourcePayloadHashValid: null,
                            BuilderAndFeatureVersionsValid: true,
                            DatasetContentHashValid: null,
                            RowCountValid: null,
                            SummariesValid: null)), null, null);
                }

                if (providedEnvelope.Manifest.SourceScope != expectedScope)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        null,
                        null,
                        DatasetVerificationStatus.Invalidated,
                        "scope_access_denied",
                        new(true, null, ConsentAndScopeValid: false, null, null, null, true, null, null, null)), null, null);
                }

                // A valid HMAC authenticates the supplied claims, but the persisted build ID
                // binds exactly one manifest. Recompute that manifest, never a hybrid.
                if (!string.Equals(persisted.Signature, providedEnvelope.Signature, StringComparison.OrdinalIgnoreCase))
                {
                    var countChanged = providedEnvelope.Manifest.RowCount != manifest.RowCount;
                    var hashChanged = providedEnvelope.Manifest.DatasetContentHash != manifest.DatasetContentHash;
                    return (FailResult(datasetBuildId, null, null, null, null,
                        countChanged || hashChanged ? DatasetVerificationStatus.ContentMismatch : DatasetVerificationStatus.Invalidated,
                        countChanged ? "row_count_mismatch" : hashChanged ? "dataset_content_hash_mismatch" : "manifest_tampered",
                        new(true, null, null, null, null, null, true, hashChanged ? false : null,
                            countChanged ? false : null, null)), null, null);
                }
            }

            if (!adapters.TryGetValue(manifest.DatasetContractVersion, out var boxedAdapter) ||
                boxedAdapter is not IDatasetLineageAdapter<TRow> adapter)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.VersionUnsupported,
                    "unsupported_dataset_contract_version",
                    new(false, null, null, null, null, null, false, null, null, null)), null, null);
            }

            var descriptor = adapter.Describe(gitSha);
            var effectiveTimestampUtc = descriptor.UsesPointInTimePrediction
                ? manifest.PredictionAtUtc!.Value
                : manifest.LabelCutoffAtUtc!.Value;

            // Step 3: Lock all pinned tasks + current candidate tasks in ascending order and verify consent & scope.
            var pinnedTaskIds = persisted.LinkedCheckpoints.Select(c => c.SourceTaskId).Distinct().Order().ToArray();
            var candidateTaskIds = await adapter.DiscoverCandidateTasksAsync(source, scope, effectiveTimestampUtc, token);
            var allLockTaskIds = pinnedTaskIds.Union(candidateTaskIds)
                .Union(scope.TaskId is int sTaskId ? [sTaskId] : [])
                .Order()
                .ToArray();

            var lockWorkspaceIds = await source.TaskRequests
                .Where(t => allLockTaskIds.Contains(t.Id) && t.WorkspaceId.HasValue)
                .Select(t => t.WorkspaceId!.Value)
                .Distinct()
                .Order()
                .ToArrayAsync(token);
            if (lockWorkspaceIds.Length > 0)
            {
                await source.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT "Id" FROM "Workspaces" WHERE "Id" = ANY({lockWorkspaceIds}) ORDER BY "Id" FOR SHARE
                    """, token);
            }
            if (allLockTaskIds.Length > 0)
            {
                await source.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT "Id" FROM "TaskRequests" WHERE "Id" = ANY({allLockTaskIds}) ORDER BY "Id" FOR NO KEY UPDATE
                    """, token);
            }

            if (!await HasRequesterAccessAsync(source, scope, token))
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    null,
                    null,
                    DatasetVerificationStatus.Invalidated,
                    scope.WorkspaceId.HasValue ? "workspace_access_lost" : "requester_access_denied",
                    new(true, null, ConsentAndScopeValid: false, null, null, null, true, null, null, null)), null, null);
            }

            // Re-verify each pinned task's existence, non-deleted state, access, consent, and consent epoch.
            if (scope.TaskId is int explicitTaskId && pinnedTaskIds.Length == 0)
            {
                var taskState = await InspectTaskAuthorizationStateAsync(source, scope, explicitTaskId, token);
                if (taskState.Status != DatasetVerificationStatus.Verified)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        null,
                        null,
                        taskState.Status,
                        taskState.Reason!,
                        new(true, null, ConsentAndScopeValid: false, null, null, null, true, null, null, null)), null, null);
                }
            }

            var currentTaskEpochs = new List<string>(persisted.LinkedCheckpoints.Length);
            foreach (var linked in persisted.LinkedCheckpoints)
            {
                var taskState = await InspectTaskAuthorizationStateAsync(source, scope, linked.SourceTaskId, token);
                if (taskState.Status != DatasetVerificationStatus.Verified)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        null,
                        null,
                        taskState.Status,
                        taskState.Reason!,
                        new(
                            ManifestVersionsValid: true,
                            CheckpointValid: null,
                            ConsentAndScopeValid: taskState.Status == DatasetVerificationStatus.SourceUnavailable ? null : false,
                            SourceEventMembershipValid: null,
                            EventMembershipHashValid: null,
                            SourcePayloadHashValid: null,
                            BuilderAndFeatureVersionsValid: true,
                            DatasetContentHashValid: null,
                            RowCountValid: null,
                            SummariesValid: null)), null, null);
                }

                if (taskState.Epoch != linked.PinnedConsentEpoch)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        null,
                        null,
                        DatasetVerificationStatus.Invalidated,
                        "consent_epoch_changed",
                        new(true, false, ConsentAndScopeValid: false, null, null, null, true, null, null, null)), null, null);
                }

                currentTaskEpochs.Add(taskState.Epoch!);
            }

            var currentOverallEpoch = DatasetCanonicalHash.ComputeConsentEpoch(key, expectedScope.ScopeHash, currentTaskEpochs);
            if (currentOverallEpoch != manifest.ConsentEpoch)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    null,
                    null,
                    DatasetVerificationStatus.Invalidated,
                    "consent_epoch_changed",
                    new(true, null, ConsentAndScopeValid: false, null, null, null, true, null, null, null)), null, null);
            }

            // Step 2, 4, 5, 6: Verify KnowledgeCheckpoints, EventId membership, and source payload hashes.
            var verifiedCheckpointsByTask = new Dictionary<int, VerifiedTaskCheckpoint>(persisted.LinkedCheckpoints.Length);
            var allCanonicalEvents = new List<DatasetCanonicalHash.CanonicalSourceEvent>();
            var allEventIds = new List<Guid>();
            var (liveCheckpointsById, rawMembersByCpId) = await ReadCheckpointsAndRawMembersBatchAsync(
                targetTx, persisted.LinkedCheckpoints, token);

            foreach (var linked in persisted.LinkedCheckpoints)
            {
                if (!liveCheckpointsById.TryGetValue(linked.CheckpointId, out var cpRow))
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.SourceUnavailable,
                        "checkpoint_missing",
                        new(true, CheckpointValid: false, ConsentAndScopeValid: true, null, null, null, true, null, null, null)), null, null);
                }

                if (cpRow.RequesterUserId != scope.RequesterUserId ||
                    cpRow.SourceTaskId != linked.SourceTaskId ||
                    cpRow.WorkspaceId != scope.WorkspaceId)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.Invalidated,
                        "checkpoint_invalid",
                        new(true, CheckpointValid: false, ConsentAndScopeValid: true, null, null, null, true, null, null, null)), null, null);
                }

                var liveCheckpoint = cpRow.Checkpoint;

                if (liveCheckpoint.EventSchemaVersion != KnowledgeCheckpointStore.EventSchemaVersion ||
                    liveCheckpoint.ProjectionVersion != KnowledgeCheckpointStore.ProjectionVersion)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.VersionUnsupported,
                        "unsupported_checkpoint_version",
                        new(false, CheckpointValid: false, ConsentAndScopeValid: true, null, null, null, true, null, null, null)), null, null);
                }

                if (liveCheckpoint.KnowledgeCutoffUtc != linked.PinnedCutoffUtc ||
                    liveCheckpoint.ConsentEpochSha256 != linked.PinnedConsentEpoch ||
                    liveCheckpoint.EventCount != linked.PinnedEventCount ||
                    liveCheckpoint.EventSetSha256 != linked.PinnedEventSetSha256)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.Invalidated,
                        "checkpoint_invalid",
                        new(true, CheckpointValid: false, ConsentAndScopeValid: true, null, null, null, true, null, null, null)), null, null);
                }

                // Purge receipt time is delivery time. The source epoch and surviving
                // membership are the evidence for this particular checkpoint.
                var rawMembers = rawMembersByCpId[linked.CheckpointId].ToArray();

                if (rawMembers.Length < linked.PinnedEventCount)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.SourceUnavailable,
                        "source_events_missing",
                        new(true, false, true, SourceEventMembershipValid: false, EventMembershipHashValid: false, null, true, null, null, null)), null, null);
                }

                if (rawMembers.Length > linked.PinnedEventCount)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.ContentMismatch,
                        "event_membership_mismatch",
                        new(true, false, true, SourceEventMembershipValid: false, EventMembershipHashValid: false, null, true, null, null, null)), null, null);
                }

                if (rawMembers.Any(m => m.SchemaVersion != DatasetLineageVersions.EventSchemaVersion))
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.VersionUnsupported,
                        "unsupported_event_schema_version",
                        new(false, false, true, true, null, null, true, null, null, null)), null, null);
                }

                var memberIds = rawMembers.Select(m => m.EventId).Order().ToArray();
                var memberSetHash = DatasetCanonicalHash.ComputeEventMembershipHash(memberIds);
                if (memberSetHash != linked.PinnedEventSetSha256)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.ContentMismatch,
                        "event_membership_mismatch",
                        new(true, false, true, SourceEventMembershipValid: false, EventMembershipHashValid: false, null, true, null, null, null)), null, null);
                }

                DatasetCanonicalHash.CanonicalSourceEvent[] canonicalEvents;
                string checkpointPayloadHash;
                try
                {
                    canonicalEvents = rawMembers
                        .Select(m => new DatasetCanonicalHash.CanonicalSourceEvent(
                            m.EventId, m.EventType, m.SchemaVersion, m.AggregateType,
                            m.OccurredAtUtc, m.CorrelationId, m.CausationId, m.PayloadJson))
                        .ToArray();
                    checkpointPayloadHash = DatasetCanonicalHash.ComputeSourcePayloadHash(canonicalEvents);
                }
                catch (JsonException)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.ContentMismatch,
                        "source_payload_hash_mismatch",
                        new(true, true, true, true, true, SourcePayloadHashValid: false, true, null, null, null)), null, null);
                }

                if (checkpointPayloadHash != linked.PayloadSha256)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.ContentMismatch,
                        "source_payload_hash_mismatch",
                        new(true, true, true, true, true, SourcePayloadHashValid: false, true, null, null, null)), null, null);
                }

                if (rawMembers.Any(m => !m.HasValidReceipt || !m.HasValidScope || m.AvailableAtUtc > liveCheckpoint.KnowledgeCutoffUtc))
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.SourceUnavailable,
                        "invalid_event_provenance",
                        new(true, false, true, false, true, true, true, null, null, null)), null, null);
                }

                CheckpointEvent[] parsedEvents;
                try
                {
                    parsedEvents = rawMembers
                        .Select(m =>
                        {
                            var env = new ClaimedEvent(
                                m.SourceSequenceNo, m.EventId, m.EventType, m.SchemaVersion,
                                m.AggregateType, m.AggregateId, m.OccurredAtUtc, m.CorrelationId,
                                m.CausationId, m.SourceType, m.SourceKey, m.PayloadJson,
                                Guid.Empty, Guid.Empty, 0);
                            var safe = SafeEvent.Parse(env);
                            if (safe.TaskId != linked.SourceTaskId || safe.IsWorkspace || env.IsPriorityPurge ||
                                env.CorrelationId == Guid.Empty || KnowledgeCheckpointStore.ControlSources.Contains(env.SourceType))
                                throw new InvalidAnalyticsEventException("invalid_payload");
                            return new CheckpointEvent(safe, m.AvailableAtUtc);
                        })
                        .ToArray();
                }
                catch (InvalidAnalyticsEventException ex)
                {
                    var isSchema = ex.Code == "unsupported_schema";
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        isSchema ? DatasetVerificationStatus.VersionUnsupported : DatasetVerificationStatus.ContentMismatch,
                        isSchema ? "unsupported_event_schema_version" : "source_payload_hash_mismatch",
                        new(!isSchema, !isSchema, true, true, true, SourcePayloadHashValid: false, true, null, null, null)), null, null);
                }

                if (KnowledgeCheckpointStore.ComputeCheckpointContentDigest(parsedEvents) != liveCheckpoint.ContentSha256)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.Invalidated,
                        "checkpoint_invalid",
                        new(true, CheckpointValid: false, ConsentAndScopeValid: true, true, true, true, true, null, null, null)), null, null);
                }

                var authorizedEvents = await checkpoints.SelectAuthorizedEventsAsync(source, parsedEvents, token);
                if (authorizedEvents.Length != parsedEvents.Length)
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        null,
                        null,
                        DatasetVerificationStatus.Invalidated,
                        "consent_ineligible",
                        new(true, true, ConsentAndScopeValid: false, true, true, true, true, null, null, null)), null, null);
                }

                allEventIds.AddRange(memberIds);
                allCanonicalEvents.AddRange(canonicalEvents);
                verifiedCheckpointsByTask[linked.SourceTaskId] = new VerifiedTaskCheckpoint(
                    linked.SourceTaskId, linked.TaskKey, liveCheckpoint, authorizedEvents, canonicalEvents, checkpointPayloadHash);
            }

            if (allEventIds.Count != manifest.SourceEventCount ||
                DatasetCanonicalHash.ComputeEventMembershipHash(allEventIds) != manifest.SourceEventMembershipHash)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.ContentMismatch,
                    "event_membership_mismatch",
                    new(true, true, true, SourceEventMembershipValid: false, EventMembershipHashValid: false, null, true, null, null, null)), null, null);
            }

            var overallPayloadHash = verifiedCheckpointsByTask.Count == 1
                ? verifiedCheckpointsByTask.Values.Single().PayloadHash
                : DatasetCanonicalHash.ComputeSourcePayloadHash(allCanonicalEvents);
            if (overallPayloadHash != manifest.SourcePayloadHash)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.ContentMismatch,
                    "source_payload_hash_mismatch",
                    new(true, true, true, true, true, SourcePayloadHashValid: false, true, null, null, null)), null, null);
            }

            // Verify anchor events of persisted rows still exist in analytics.events.
            if (!await AllRowAnchorEventsPresentAsync(targetTx, persisted.Rows, token))
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.SourceUnavailable,
                    "source_events_missing",
                    new(true, true, true, SourceEventMembershipValid: false, EventMembershipHashValid: false, true, true, null, null, null)), null, null);
            }

            // Step 8, 9, 10: Recompute dataset deterministically from verified source & checkpoint evidence.
            DatasetAdapterEvaluation<TRow> recomputed;
            using (Diagnostics.StartActivity("dataset_recomputation"))
            {
                recomputed = await adapter.EvaluateAsync(
                    source,
                    targetTx,
                    scope,
                    effectiveTimestampUtc,
                    verifiedCheckpointsByTask,
                    key,
                    token);
            }

            // Check if a previously pinned row lost its source domain provenance (e.g. retention deleted snapshot/activity).
            foreach (var pinnedRow in persisted.Rows)
            {
                if (pinnedRow.SnapshotEventId.HasValue &&
                    !await source.TaskPlanningSnapshots.AnyAsync(s => s.TaskRequestId == pinnedRow.SourceTaskId, token))
                {
                    return (FailResult(
                        datasetBuildId,
                        manifest.DatasetContractVersion,
                        manifest.KnowledgeCheckpointId,
                        manifest.DatasetContentHash,
                        manifest.RowCount,
                        DatasetVerificationStatus.SourceUnavailable,
                        "source_provenance_unavailable",
                        new(true, true, true, true, true, true, true, null, null, null)), null, null);
                }
            }

            if (recomputed.HasUnpinnedTargetEvidence)
            {
                return (FailResult(
                    datasetBuildId,
                    manifest.DatasetContractVersion,
                    manifest.KnowledgeCheckpointId,
                    manifest.DatasetContentHash,
                    manifest.RowCount,
                    DatasetVerificationStatus.ContentMismatch,
                    "event_membership_mismatch",
                    new(true, true, true, SourceEventMembershipValid: false, EventMembershipHashValid: false, true, true, null, null, null)), null, null);
            }

            string recomputedContentHash;
            (DatasetCanonicalHash.CanonicalRowDescriptor<TRow> Descriptor, string RowHash)[] recomputedOrderedRows;
            using (Diagnostics.StartActivity("canonical_hashing"))
            {
                var hashParams = new DatasetCanonicalHash.ContentHashParameters(
                    DatasetContractVersion: descriptor.DatasetContractVersion,
                    EventSchemaVersion: descriptor.EventSchemaVersion,
                    ProjectionSchemaVersion: descriptor.ProjectionSchemaVersion,
                    FeatureContract: descriptor.FeatureContract,
                    FeatureSchemaVersion: descriptor.FeatureSchemaVersion,
                    LabelContract: descriptor.LabelContract,
                    LabelSchemaVersion: descriptor.LabelSchemaVersion,
                    PredictionAtUtc: manifest.PredictionAtUtc,
                    LabelCutoffAtUtc: manifest.LabelCutoffAtUtc);

                var rowDescriptors = recomputed.Rows
                    .Select(r => new DatasetCanonicalHash.CanonicalRowDescriptor<TRow>(
                        r.SubjectType, r.SubjectKey, r.PredictionAtUtc, r.Row))
                    .ToArray();

                (recomputedContentHash, recomputedOrderedRows) =
                    DatasetCanonicalHash.ComputeDatasetContentHash(hashParams, rowDescriptors);
            }

            var rowCountMatches = recomputedOrderedRows.Length == manifest.RowCount;
            var contentHashMatches = recomputedContentHash == manifest.DatasetContentHash &&
                recomputedOrderedRows.Length == manifest.RowProvenance.Count &&
                recomputedOrderedRows.Zip(manifest.RowProvenance).All(pair =>
                    pair.First.RowHash == pair.Second.RowContentHash &&
                    pair.First.Descriptor.SubjectType == pair.Second.SubjectType &&
                    pair.First.Descriptor.SubjectKey == pair.Second.SubjectKey &&
                    pair.First.Descriptor.PredictionAtUtc == pair.Second.PredictionAtUtc);

            var summariesMatch =
                DatasetCanonicalHash.SerializeCanonical(recomputed.QualitySummary)
                    .AsSpan().SequenceEqual(DatasetCanonicalHash.SerializeCanonical(manifest.QualitySummary)) &&
                DatasetCanonicalHash.SerializeCanonical(recomputed.EligibilitySummary)
                    .AsSpan().SequenceEqual(DatasetCanonicalHash.SerializeCanonical(manifest.EligibilitySummary));

            if (!rowCountMatches || !contentHashMatches || !summariesMatch)
            {
                var mismatchReason = !rowCountMatches
                    ? "row_count_mismatch"
                    : !contentHashMatches
                        ? "dataset_content_hash_mismatch"
                        : "summary_mismatch";

                return (new DatasetLineageVerificationResult(
                    LineageContract: DatasetLineageVersions.Contract,
                    LineageSchemaVersion: DatasetLineageVersions.SchemaVersion,
                    DatasetBuildId: datasetBuildId,
                    DatasetContractVersion: manifest.DatasetContractVersion,
                    KnowledgeCheckpointId: manifest.KnowledgeCheckpointId,
                    DatasetContentHash: manifest.DatasetContentHash,
                    RecomputedContentHash: recomputedContentHash,
                    RowCount: manifest.RowCount,
                    RecomputedRowCount: recomputedOrderedRows.Length,
                    VerificationStatus: DatasetVerificationStatus.ContentMismatch,
                    InvalidationReason: mismatchReason,
                    Checks: new(
                        ManifestVersionsValid: true,
                        CheckpointValid: true,
                        ConsentAndScopeValid: true,
                        SourceEventMembershipValid: true,
                        EventMembershipHashValid: true,
                        SourcePayloadHashValid: true,
                        BuilderAndFeatureVersionsValid: true,
                        DatasetContentHashValid: contentHashMatches,
                        RowCountValid: rowCountMatches,
                        SummariesValid: summariesMatch)), null, null);
            }

            await targetTx.CommitAsync(token);
            await sourceTx.CommitAsync(token);

            var verifiedResult = new DatasetLineageVerificationResult(
                LineageContract: DatasetLineageVersions.Contract,
                LineageSchemaVersion: DatasetLineageVersions.SchemaVersion,
                DatasetBuildId: datasetBuildId,
                DatasetContractVersion: manifest.DatasetContractVersion,
                KnowledgeCheckpointId: manifest.KnowledgeCheckpointId,
                DatasetContentHash: manifest.DatasetContentHash,
                RecomputedContentHash: recomputedContentHash,
                RowCount: manifest.RowCount,
                RecomputedRowCount: recomputedOrderedRows.Length,
                VerificationStatus: DatasetVerificationStatus.Verified,
                InvalidationReason: null,
                Checks: new(
                    ManifestVersionsValid: true,
                    CheckpointValid: true,
                    ConsentAndScopeValid: true,
                    SourceEventMembershipValid: true,
                    EventMembershipHashValid: true,
                    SourcePayloadHashValid: true,
                    BuilderAndFeatureVersionsValid: true,
                    DatasetContentHashValid: true,
                    RowCountValid: true,
                    SummariesValid: true));

            var outputRows = includeRows
                ? recomputedOrderedRows.Select(r => r.Descriptor.CanonicalRowPayload).ToArray()
                : null;
            return (verifiedResult, manifest, outputRows);
        }
        catch (InvalidAnalyticsEventException ex) when (ex.Code is "missing_provenance" or "missing_revocation_provenance")
        {
            return (FailResult(
                datasetBuildId,
                providedEnvelope?.DatasetContractVersion,
                providedEnvelope?.KnowledgeCheckpointId,
                null,
                null,
                DatasetVerificationStatus.SourceUnavailable,
                "source_provenance_unavailable",
                new(true, null, null, false, null, null, true, null, null, null)), null, null);
        }
        catch (InvalidAnalyticsEventException ex) when (ex.Code == "unsupported_schema")
        {
            return (FailResult(
                datasetBuildId,
                providedEnvelope?.DatasetContractVersion,
                providedEnvelope?.KnowledgeCheckpointId,
                null,
                null,
                DatasetVerificationStatus.VersionUnsupported,
                "unsupported_event_schema_version",
                new(false, null, null, null, null, null, false, null, null, null)), null, null);
        }
        catch (JsonException)
        {
            return (FailResult(datasetBuildId, null, null, null, null, DatasetVerificationStatus.ContentMismatch,
                "manifest_tampered", new(null, null, null, null, null, null, null, null, null, null)), null, null);
        }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "3F000" or "42703")
        {
            return (FailResult(
                datasetBuildId,
                providedEnvelope?.DatasetContractVersion,
                providedEnvelope?.KnowledgeCheckpointId,
                null,
                null,
                DatasetVerificationStatus.SourceUnavailable,
                "lineage_schema_unavailable",
                new(null, null, null, null, null, null, null, null, null, null)), null, null);
        }
        catch (Exception ex) when (ex is NpgsqlException or OperationCanceledException)
        {
            return (FailResult(
                datasetBuildId,
                providedEnvelope?.DatasetContractVersion,
                providedEnvelope?.KnowledgeCheckpointId,
                null,
                null,
                DatasetVerificationStatus.SourceUnavailable,
                "database_unavailable",
                new(null, null, null, null, null, null, null, null, null, null)), null, null);
        }
    }

    private (string Reason, bool ManifestVersionsValid, bool BuilderAndFeatureValid)? CheckManifestVersions(
        DatasetLineageManifest manifest)
    {
        if (manifest.LineageContract != DatasetLineageVersions.Contract ||
            manifest.LineageSchemaVersion != DatasetLineageVersions.SchemaVersion)
            return ("unsupported_lineage_schema_version", false, true);

        if (manifest.HashSpecVersion != DatasetLineageVersions.HashSpec)
            return ("unsupported_hash_spec_version", false, true);

        if (!adapters.TryGetValue(manifest.DatasetContractVersion, out var boxed))
            return ("unsupported_dataset_contract_version", false, false);

        var descriptor = boxed switch
        {
            IDatasetLineageAdapter<CreationDelayRow> cd => cd.Describe(gitSha),
            _ => throw new InvalidOperationException("Unsupported adapter registration.")
        };

        if (manifest.EventSchemaVersion != descriptor.EventSchemaVersion)
            return ("unsupported_event_schema_version", false, true);

        if (manifest.ProjectionSchemaVersion != descriptor.ProjectionSchemaVersion)
            return ("unsupported_projection_schema_version", false, true);

        if (manifest.LabelContract != descriptor.LabelContract ||
            manifest.LabelSchemaVersion != descriptor.LabelSchemaVersion)
            return ("unsupported_label_schema_version", false, true);

        if (manifest.FeatureContract != descriptor.FeatureContract ||
            manifest.FeatureSchemaVersion != descriptor.FeatureSchemaVersion)
            return ("unsupported_feature_schema_version", true, false);

        if (manifest.BuilderVersion != descriptor.BuilderVersion)
            return ("unsupported_builder_version", true, false);

        return null;
    }

    private async Task<VerifiedTaskCheckpoint> VerifyExistingCheckpointForBuildAsync(
        TaskTrackerDbContext source,
        NpgsqlTransaction targetTx,
        CreationDelayScope scope,
        int taskId,
        Guid checkpointId,
        CancellationToken ct)
    {
        var cpScope = new KnowledgeScope(scope.RequesterUserId, taskId, scope.WorkspaceId);
        var auth = await KnowledgeCheckpointStore.TryReadScopeEpochAsync(source, cpScope, ct)
            ?? throw new InvalidOperationException("The knowledge checkpoint or its event evidence is unavailable in this scope.");

        var checkpoint = await KnowledgeCheckpointStore.ReadCheckpointInTransactionAsync(targetTx, cpScope, checkpointId, ct);
        if (checkpoint is null ||
            checkpoint.ConsentEpochSha256 != auth.Epoch ||
            checkpoint.EventSchemaVersion != KnowledgeCheckpointStore.EventSchemaVersion ||
            checkpoint.ProjectionVersion != KnowledgeCheckpointStore.ProjectionVersion)
        {
            throw new InvalidOperationException("The knowledge checkpoint or its event evidence is unavailable in this scope.");
        }

        var rawMembers = await ReadRawCheckpointMembersAsync(targetTx, checkpoint, ct);
        if (rawMembers.Length != checkpoint.EventCount ||
            rawMembers.Any(m => !m.HasValidReceipt || !m.HasValidScope || m.AvailableAtUtc > checkpoint.KnowledgeCutoffUtc))
        {
            throw new InvalidOperationException("The knowledge checkpoint or its event evidence is unavailable in this scope.");
        }

        var parsed = rawMembers
            .Select(m =>
            {
                var env = new ClaimedEvent(
                    m.SourceSequenceNo, m.EventId, m.EventType, m.SchemaVersion,
                    m.AggregateType, m.AggregateId, m.OccurredAtUtc, m.CorrelationId,
                    m.CausationId, m.SourceType, m.SourceKey, m.PayloadJson,
                    Guid.Empty, Guid.Empty, 0);
                return new CheckpointEvent(SafeEvent.Parse(env), m.AvailableAtUtc);
            })
            .ToArray();

        var ids = KnowledgeCheckpointStore.SortedEventIds(parsed);
        if (DatasetCanonicalHash.ComputeEventMembershipHash(ids) != checkpoint.EventSetSha256 ||
            KnowledgeCheckpointStore.ComputeCheckpointContentDigest(parsed) != checkpoint.ContentSha256 ||
            (await checkpoints.SelectAuthorizedEventsAsync(source, parsed, ct)).Length != parsed.Length)
        {
            throw new InvalidOperationException("The knowledge checkpoint or its event evidence is unavailable in this scope.");
        }

        var canonicalEvents = rawMembers
            .Select(m => new DatasetCanonicalHash.CanonicalSourceEvent(
                m.EventId, m.EventType, m.SchemaVersion, m.AggregateType,
                m.OccurredAtUtc, m.CorrelationId, m.CausationId, m.PayloadJson))
            .ToArray();
        var payloadHash = DatasetCanonicalHash.ComputeSourcePayloadHash(canonicalEvents);
        var taskKey = DatasetCanonicalHash.SignId(key, "task", taskId);

        return new VerifiedTaskCheckpoint(taskId, taskKey, checkpoint, parsed, canonicalEvents, payloadHash);
    }

    private async Task<Dictionary<int, VerifiedTaskCheckpoint>> CaptureCheckpointsForTasksAsync(
        TaskTrackerDbContext source,
        NpgsqlTransaction targetTx,
        CreationDelayScope scope,
        int[] taskIds,
        CancellationToken ct)
    {
        if (taskIds.Length == 0)
            return [];

        var (cutoffUtc, observedByTask) = await KnowledgeCheckpointStore.ObserveTasksInTransactionAsync(
            targetTx, taskIds, CreationDelayDataset.MaxEvents, ct);

        var prepared = new List<(int TaskId, string TaskKey, KnowledgeCheckpoint Draft, CheckpointEvent[] Authorized, Guid[] Ids)>(taskIds.Length);
        var allAvailabilityIds = new List<Guid>();

        foreach (var taskId in taskIds)
        {
            var cpScope = new KnowledgeScope(scope.RequesterUserId, taskId, scope.WorkspaceId);
            var auth = await KnowledgeCheckpointStore.TryReadScopeEpochAsync(source, cpScope, ct)
                ?? throw new InvalidOperationException("Task consent eligibility changed during dataset build.");

            var observed = observedByTask[taskId].ToArray();
            var authorized = await checkpoints.SelectAuthorizedEventsAsync(source, observed, ct);
            var ids = KnowledgeCheckpointStore.SortedEventIds(authorized);
            var eventSetHash = DatasetCanonicalHash.ComputeEventMembershipHash(ids);
            var contentDigest = KnowledgeCheckpointStore.ComputeCheckpointContentDigest(authorized);
            var draft = new KnowledgeCheckpoint(
                Guid.NewGuid(),
                default,
                cutoffUtc,
                cpScope,
                auth.Epoch,
                eventSetHash,
                contentDigest,
                ids.Length,
                KnowledgeCheckpointStore.EventSchemaVersion,
                KnowledgeCheckpointStore.ProjectionVersion,
                auth.HasSnapshot);

            allAvailabilityIds.AddRange(ids);
            prepared.Add((taskId, DatasetCanonicalHash.SignId(key, "task", taskId), draft, authorized, ids));
        }

        if (allAvailabilityIds.Count > 0)
        {
            await KnowledgeCheckpointStore.InsertAvailabilityBatchAsync(
                targetTx, allAvailabilityIds.Distinct().Order().ToArray(), cutoffUtc, ct);
        }

        var result = new Dictionary<int, VerifiedTaskCheckpoint>(prepared.Count);
        foreach (var item in prepared)
        {
            var persistedCheckpoint = await KnowledgeCheckpointStore.InsertCheckpointInTransactionAsync(
                targetTx, item.Draft, item.Ids, ct);
            var canonicalEvents = item.Authorized
                .Select(e =>
                {
                    var env = e.Event.Envelope;
                    return new DatasetCanonicalHash.CanonicalSourceEvent(
                        env.EventId, env.EventType, env.SchemaVersion, env.AggregateType,
                        env.OccurredAtUtc, env.CorrelationId, env.CausationId, env.Payload);
                })
                .ToArray();
            var payloadHash = DatasetCanonicalHash.ComputeSourcePayloadHash(canonicalEvents);
            result[item.TaskId] = new VerifiedTaskCheckpoint(
                item.TaskId, item.TaskKey, persistedCheckpoint, item.Authorized, canonicalEvents, payloadHash);
        }

        return result;
    }

    private async Task<int[]> PreDiscoverTasksAsync<TRow>(
        IDatasetLineageAdapter<TRow> adapter,
        CreationDelayScope scope,
        DateTime timestampUtc,
        CancellationToken ct)
    {
        await using var source = DatasetSourceAccess.CreateSourceContext(connections);
        await DatasetSourceAccess.VerifyRequesterAsync(source, scope, ct);
        return await adapter.DiscoverCandidateTasksAsync(source, scope, timestampUtc, ct);
    }

    private static async Task<bool> HasRequesterAccessAsync(
        TaskTrackerDbContext source,
        CreationDelayScope scope,
        CancellationToken ct)
    {
        if (!await source.Users.AnyAsync(u => u.Id == scope.RequesterUserId && u.Status, ct))
            return false;
        if (scope.WorkspaceId is int wsId &&
            !await source.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == wsId && m.UserId == scope.RequesterUserId && m.IsActive, ct))
            return false;
        return true;
    }

    private static async Task<(string Status, string? Reason, string? Epoch)> InspectTaskAuthorizationStateAsync(
        TaskTrackerDbContext source,
        CreationDelayScope scope,
        int taskId,
        CancellationToken ct)
    {
        var task = await source.TaskRequests
            .Where(t => t.Id == taskId)
            .Select(t => new
            {
                t.Id,
                t.OwnerId,
                t.WorkspaceId,
                t.Activity,
                t.DeletedAt,
                t.MlConsentGranted,
                t.MlConsentGrantedAt,
                t.MlConsentRevokedAt,
                t.MlConsentPolicyVersion,
                HasRequesterAccess = t.WorkspaceId != null
                    ? t.Workspace!.Members.Any(m => m.UserId == scope.RequesterUserId && m.IsActive)
                    : (t.OwnerId == scope.RequesterUserId ||
                       t.TaskShares.Any(s => s.SharedWithUserId == scope.RequesterUserId &&
                           s.Permission >= TaskPermission.View && s.Permission <= TaskPermission.Manage))
            })
            .SingleOrDefaultAsync(ct);

        if (task is null)
            return (DatasetVerificationStatus.SourceUnavailable, "source_task_missing", null);

        if (scope.WorkspaceId.HasValue && task.WorkspaceId != scope.WorkspaceId)
            return (DatasetVerificationStatus.Invalidated, "scope_access_denied", null);

        if (!task.HasRequesterAccess)
            return (DatasetVerificationStatus.Invalidated, task.WorkspaceId.HasValue ? "workspace_access_lost" : "task_access_lost", null);

        if (!task.Activity || task.DeletedAt.HasValue)
            return (DatasetVerificationStatus.Invalidated, "task_deleted", null);

        if (!task.MlConsentGranted || !task.MlConsentGrantedAt.HasValue || task.MlConsentRevokedAt.HasValue ||
            task.MlConsentPolicyVersion != TaskMlConsentEvent.CurrentPolicyVersion)
            return (DatasetVerificationStatus.Invalidated, "consent_revoked", null);

        var cpScope = new KnowledgeScope(scope.RequesterUserId, taskId, scope.WorkspaceId);
        var auth = await KnowledgeCheckpointStore.TryReadScopeEpochAsync(source, cpScope, ct, includeParticipation: false);
        if (auth is null)
            return (DatasetVerificationStatus.Invalidated, "consent_revoked", null);

        return (DatasetVerificationStatus.Verified, null, auth.Value.Epoch);
    }

    private static async Task LockTargetTasksAsync(NpgsqlTransaction tx, int[] taskIds, CancellationToken ct)
    {
        if (taskIds.Length == 0) return;
        await using var command = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(1413567553, id) FROM unnest(@ids) AS ids(id) ORDER BY id
            """, tx.Connection, tx);
        command.Parameters.AddWithValue("ids", taskIds.Distinct().Order().ToArray());
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<DateTime> ReadTargetClockUtcAsync(NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT clock_timestamp()", tx.Connection, tx);
        return (DateTime)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task InsertLineageBuildAsync<TRow>(
        NpgsqlTransaction tx,
        CreationDelayScope scope,
        DatasetLineageManifest manifest,
        string signature,
        VerifiedTaskCheckpoint[] orderedCheckpoints,
        List<(EvaluatedDatasetRow<TRow> Source, DatasetRowProvenance Provenance)> rows,
        CancellationToken ct)
    {
        await using (var buildCmd = new NpgsqlCommand("""
            INSERT INTO analytics.dataset_lineage_builds (
                dataset_build_id, lineage_contract, lineage_schema_version, hash_spec_version,
                dataset_contract_version, created_at_utc, requester_user_id, workspace_id, source_task_id,
                scope_kind, workspace_key, task_key, scope_hash, pinned_knowledge_checkpoint_id,
                expected_checkpoint_count, prediction_at_utc, label_cutoff_at_utc, consent_epoch_sha256,
                event_schema_version, projection_schema_version, feature_contract, feature_schema_version,
                label_contract, label_schema_version, builder_version, source_event_count,
                source_event_membership_sha256, source_payload_sha256, row_count, dataset_content_sha256,
                quality_summary, eligibility_summary, signature_hmac_sha256
            ) VALUES (
                @id, @lineage_contract, @lineage_schema_version, @hash_spec,
                @dataset_contract, @created_at, @user_id, @workspace_id, @task_id,
                @scope_kind, @workspace_key, @task_key, @scope_hash, @pinned_cp,
                @expected_cp_count, @prediction_at, @label_cutoff_at, @consent_epoch,
                @event_schema_version, @projection_schema_version, @feature_contract, @feature_schema_version,
                @label_contract, @label_schema_version, @builder_version, @source_event_count,
                @membership_hash, @payload_hash, @row_count, @content_hash,
                @quality_summary, @eligibility_summary, @signature
            )
            """, tx.Connection, tx))
        {
            buildCmd.Parameters.AddWithValue("id", manifest.DatasetBuildId);
            buildCmd.Parameters.AddWithValue("lineage_contract", manifest.LineageContract);
            buildCmd.Parameters.AddWithValue("lineage_schema_version", manifest.LineageSchemaVersion);
            buildCmd.Parameters.AddWithValue("hash_spec", manifest.HashSpecVersion);
            buildCmd.Parameters.AddWithValue("dataset_contract", manifest.DatasetContractVersion);
            buildCmd.Parameters.AddWithValue("created_at", manifest.CreatedAtUtc);
            buildCmd.Parameters.AddWithValue("user_id", scope.RequesterUserId);
            buildCmd.Parameters.AddWithValue("workspace_id", NpgsqlDbType.Integer, (object?)scope.WorkspaceId ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("task_id", NpgsqlDbType.Integer, (object?)scope.TaskId ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("scope_kind", manifest.SourceScope.ScopeKind);
            buildCmd.Parameters.AddWithValue("workspace_key", NpgsqlDbType.Varchar, (object?)manifest.SourceScope.WorkspaceKey ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("task_key", NpgsqlDbType.Varchar, (object?)manifest.SourceScope.TaskKey ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("scope_hash", manifest.SourceScope.ScopeHash);
            buildCmd.Parameters.AddWithValue("pinned_cp", NpgsqlDbType.Uuid, (object?)manifest.KnowledgeCheckpointId ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("expected_cp_count", orderedCheckpoints.Length);
            buildCmd.Parameters.AddWithValue("prediction_at", NpgsqlDbType.TimestampTz, (object?)manifest.PredictionAtUtc ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("label_cutoff_at", NpgsqlDbType.TimestampTz, (object?)manifest.LabelCutoffAtUtc ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("consent_epoch", manifest.ConsentEpoch);
            buildCmd.Parameters.AddWithValue("event_schema_version", manifest.EventSchemaVersion);
            buildCmd.Parameters.AddWithValue("projection_schema_version", NpgsqlDbType.Integer, (object?)manifest.ProjectionSchemaVersion ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("feature_contract", manifest.FeatureContract);
            buildCmd.Parameters.AddWithValue("feature_schema_version", manifest.FeatureSchemaVersion);
            buildCmd.Parameters.AddWithValue("label_contract", NpgsqlDbType.Varchar, (object?)manifest.LabelContract ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("label_schema_version", NpgsqlDbType.Integer, (object?)manifest.LabelSchemaVersion ?? DBNull.Value);
            buildCmd.Parameters.AddWithValue("builder_version", manifest.BuilderVersion);
            buildCmd.Parameters.AddWithValue("source_event_count", manifest.SourceEventCount);
            buildCmd.Parameters.AddWithValue("membership_hash", manifest.SourceEventMembershipHash);
            buildCmd.Parameters.AddWithValue("payload_hash", manifest.SourcePayloadHash);
            buildCmd.Parameters.AddWithValue("row_count", manifest.RowCount);
            buildCmd.Parameters.AddWithValue("content_hash", manifest.DatasetContentHash);
            buildCmd.Parameters.AddWithValue("quality_summary", NpgsqlDbType.Jsonb,
                DatasetCanonicalHash.SerializeCanonical(manifest.QualitySummary));
            buildCmd.Parameters.AddWithValue("eligibility_summary", NpgsqlDbType.Jsonb,
                DatasetCanonicalHash.SerializeCanonical(manifest.EligibilitySummary));
            buildCmd.Parameters.AddWithValue("signature", signature);
            await buildCmd.ExecuteNonQueryAsync(ct);
        }

        if (orderedCheckpoints.Length > 0)
        {
            await using var cpCmd = new NpgsqlCommand("""
                INSERT INTO analytics.dataset_lineage_checkpoints (
                    dataset_build_id, checkpoint_ordinal, checkpoint_id, source_task_id, task_key,
                    pinned_cutoff_utc, pinned_consent_epoch_sha256, pinned_event_count,
                    pinned_event_set_sha256, payload_sha256
                )
                SELECT @build_id, ordinal, checkpoint_id, source_task_id, task_key,
                    cutoff_utc, consent_epoch, event_count, event_set_hash, payload_hash
                FROM unnest(@ordinals, @cp_ids, @task_ids, @task_keys, @cutoffs, @epochs, @counts, @set_hashes, @payload_hashes)
                    AS b(ordinal, checkpoint_id, source_task_id, task_key, cutoff_utc, consent_epoch, event_count, event_set_hash, payload_hash)
                """, tx.Connection, tx);
            cpCmd.Parameters.AddWithValue("build_id", manifest.DatasetBuildId);
            cpCmd.Parameters.AddWithValue("ordinals", Enumerable.Range(0, orderedCheckpoints.Length).ToArray());
            cpCmd.Parameters.AddWithValue("cp_ids", orderedCheckpoints.Select(c => c.Checkpoint.CheckpointId).ToArray());
            cpCmd.Parameters.AddWithValue("task_ids", orderedCheckpoints.Select(c => c.SourceTaskId).ToArray());
            cpCmd.Parameters.AddWithValue("task_keys", orderedCheckpoints.Select(c => c.TaskKey).ToArray());
            cpCmd.Parameters.AddWithValue("cutoffs", orderedCheckpoints.Select(c => c.Checkpoint.KnowledgeCutoffUtc).ToArray());
            cpCmd.Parameters.AddWithValue("epochs", orderedCheckpoints.Select(c => c.Checkpoint.ConsentEpochSha256).ToArray());
            cpCmd.Parameters.AddWithValue("counts", orderedCheckpoints.Select(c => c.Checkpoint.EventCount).ToArray());
            cpCmd.Parameters.AddWithValue("set_hashes", orderedCheckpoints.Select(c => c.Checkpoint.EventSetSha256).ToArray());
            cpCmd.Parameters.AddWithValue("payload_hashes", orderedCheckpoints.Select(c => c.PayloadHash).ToArray());
            await cpCmd.ExecuteNonQueryAsync(ct);
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var (src, prov) = rows[i];
            await using var rowCmd = new NpgsqlCommand("""
                INSERT INTO analytics.dataset_lineage_rows (
                    dataset_build_id, row_index, checkpoint_id, source_task_id, subject_type, subject_key,
                    prediction_at_utc, snapshot_event_id, creation_event_id, completion_event_id,
                    quality_flags, missingness_status, eligibility_policy, eligible, eligibility_reason,
                    row_content_sha256
                ) VALUES (
                    @build_id, @row_index, @cp_id, @task_id, @subject_type, @subject_key,
                    @prediction_at, @snapshot_id, @creation_id, @completion_id,
                    @quality_flags, @missingness_status, @eligibility_policy, @eligible, @eligibility_reason,
                    @row_hash
                )
                """, tx.Connection, tx);
            rowCmd.Parameters.AddWithValue("build_id", manifest.DatasetBuildId);
            rowCmd.Parameters.AddWithValue("row_index", prov.RowIndex);
            rowCmd.Parameters.AddWithValue("cp_id", prov.KnowledgeCheckpointId);
            rowCmd.Parameters.AddWithValue("task_id", src.SourceTaskId);
            rowCmd.Parameters.AddWithValue("subject_type", prov.SubjectType);
            rowCmd.Parameters.AddWithValue("subject_key", prov.SubjectKey);
            rowCmd.Parameters.AddWithValue("prediction_at", prov.PredictionAtUtc);
            rowCmd.Parameters.AddWithValue("snapshot_id", NpgsqlDbType.Uuid, (object?)prov.AnchorEvents.SnapshotEventId ?? DBNull.Value);
            rowCmd.Parameters.AddWithValue("creation_id", NpgsqlDbType.Uuid, (object?)prov.AnchorEvents.CreationEventId ?? DBNull.Value);
            rowCmd.Parameters.AddWithValue("completion_id", NpgsqlDbType.Uuid, (object?)prov.AnchorEvents.CompletionEventId ?? DBNull.Value);
            rowCmd.Parameters.AddWithValue("quality_flags", prov.QualityFlags.ToArray());
            rowCmd.Parameters.AddWithValue("missingness_status", prov.MissingnessStatus);
            rowCmd.Parameters.AddWithValue("eligibility_policy", prov.Eligibility.PolicyVersion);
            rowCmd.Parameters.AddWithValue("eligible", prov.Eligibility.Eligible);
            rowCmd.Parameters.AddWithValue("eligibility_reason", prov.Eligibility.Reason);
            rowCmd.Parameters.AddWithValue("row_hash", prov.RowContentHash);
            await rowCmd.ExecuteNonQueryAsync(ct);
        }
    }

    private enum PersistedLookupStatus { Found, NotFound, ScopeMismatch }

    private sealed record LinkedCheckpointRecord(
        int Ordinal,
        Guid CheckpointId,
        int SourceTaskId,
        string TaskKey,
        DateTime PinnedCutoffUtc,
        string PinnedConsentEpoch,
        int PinnedEventCount,
        string PinnedEventSetSha256,
        string PayloadSha256);

    private sealed record PersistedRowRecord(
        int SourceTaskId,
        Guid? SnapshotEventId,
        Guid? CreationEventId,
        Guid? CompletionEventId,
        DatasetRowProvenance Provenance);

    private sealed record PersistedBuildRecord(
        int ExpectedCheckpointCount,
        string Signature,
        LinkedCheckpointRecord[] LinkedCheckpoints,
        PersistedRowRecord[] Rows,
        DatasetLineageManifest ReconstructedManifest);

    private static async Task<(PersistedLookupStatus Status, PersistedBuildRecord? Record)> ReadPersistedBuildAsync(
        NpgsqlTransaction tx,
        CreationDelayScope scope,
        Guid datasetBuildId,
        CancellationToken ct)
    {
        await using var buildCmd = new NpgsqlCommand("""
            SELECT requester_user_id, workspace_id, source_task_id,
                lineage_contract, lineage_schema_version, hash_spec_version, dataset_contract_version,
                created_at_utc, scope_kind, workspace_key, task_key, scope_hash,
                pinned_knowledge_checkpoint_id, expected_checkpoint_count, prediction_at_utc, label_cutoff_at_utc,
                consent_epoch_sha256, event_schema_version, projection_schema_version,
                feature_contract, feature_schema_version, label_contract, label_schema_version,
                builder_version, source_event_count, source_event_membership_sha256, source_payload_sha256,
                row_count, dataset_content_sha256, quality_summary::text, eligibility_summary::text,
                signature_hmac_sha256
            FROM analytics.dataset_lineage_builds
            WHERE dataset_build_id = @id
            """, tx.Connection, tx);
        buildCmd.Parameters.AddWithValue("id", datasetBuildId);

        int dbUserId;
        int? dbWorkspaceId;
        int? dbTaskId;
        string lineageContract, hashSpec, datasetContract, scopeKind, scopeHash, consentEpoch, featureContract, builderVersion;
        string? workspaceKey, taskKey, labelContract;
        int lineageSchemaVersion, expectedCpCount, eventSchemaVersion, featureSchemaVersion, sourceEventCount, rowCount;
        int? projectionSchemaVersion, labelSchemaVersion;
        DateTime createdAtUtc;
        DateTime? predictionAtUtc, labelCutoffAtUtc;
        Guid? pinnedCpId;
        string membershipHash, payloadHash, contentHash, qualityJson, eligibilityJson, signature;

        await using (var reader = await buildCmd.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
                return (PersistedLookupStatus.NotFound, null);

            dbUserId = reader.GetInt32(0);
            dbWorkspaceId = reader.IsDBNull(1) ? null : reader.GetInt32(1);
            dbTaskId = reader.IsDBNull(2) ? null : reader.GetInt32(2);

            if (dbUserId != scope.RequesterUserId ||
                dbWorkspaceId != scope.WorkspaceId ||
                dbTaskId != scope.TaskId)
            {
                return (PersistedLookupStatus.ScopeMismatch, null);
            }

            lineageContract = reader.GetString(3);
            lineageSchemaVersion = reader.GetInt32(4);
            hashSpec = reader.GetString(5);
            datasetContract = reader.GetString(6);
            createdAtUtc = reader.GetDateTime(7);
            scopeKind = reader.GetString(8);
            workspaceKey = reader.IsDBNull(9) ? null : reader.GetString(9);
            taskKey = reader.IsDBNull(10) ? null : reader.GetString(10);
            scopeHash = reader.GetString(11);
            pinnedCpId = reader.IsDBNull(12) ? null : reader.GetGuid(12);
            expectedCpCount = reader.GetInt32(13);
            predictionAtUtc = reader.IsDBNull(14) ? null : reader.GetDateTime(14);
            labelCutoffAtUtc = reader.IsDBNull(15) ? null : reader.GetDateTime(15);
            consentEpoch = reader.GetString(16);
            eventSchemaVersion = reader.GetInt32(17);
            projectionSchemaVersion = reader.IsDBNull(18) ? null : reader.GetInt32(18);
            featureContract = reader.GetString(19);
            featureSchemaVersion = reader.GetInt32(20);
            labelContract = reader.IsDBNull(21) ? null : reader.GetString(21);
            labelSchemaVersion = reader.IsDBNull(22) ? null : reader.GetInt32(22);
            builderVersion = reader.GetString(23);
            sourceEventCount = reader.GetInt32(24);
            membershipHash = reader.GetString(25);
            payloadHash = reader.GetString(26);
            rowCount = reader.GetInt32(27);
            contentHash = reader.GetString(28);
            qualityJson = reader.GetString(29);
            eligibilityJson = reader.GetString(30);
            signature = reader.GetString(31);
        }

        var linkedCheckpoints = new List<LinkedCheckpointRecord>();
        await using (var cpCmd = new NpgsqlCommand("""
            SELECT checkpoint_ordinal, checkpoint_id, source_task_id, task_key,
                pinned_cutoff_utc, pinned_consent_epoch_sha256, pinned_event_count,
                pinned_event_set_sha256, payload_sha256
            FROM analytics.dataset_lineage_checkpoints
            WHERE dataset_build_id = @id
            ORDER BY checkpoint_ordinal
            """, tx.Connection, tx))
        {
            cpCmd.Parameters.AddWithValue("id", datasetBuildId);
            await using var reader = await cpCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                linkedCheckpoints.Add(new LinkedCheckpointRecord(
                    reader.GetInt32(0),
                    reader.GetGuid(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetDateTime(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetString(7),
                    reader.GetString(8)));
            }
        }

        var cpMap = linkedCheckpoints.ToDictionary(c => c.CheckpointId, c => c.PinnedEventSetSha256);
        var persistedRows = new List<PersistedRowRecord>();
        await using (var rowCmd = new NpgsqlCommand("""
            SELECT row_index, checkpoint_id, source_task_id, subject_type, subject_key,
                prediction_at_utc, snapshot_event_id, creation_event_id, completion_event_id,
                quality_flags, missingness_status, eligibility_policy, eligible, eligibility_reason,
                row_content_sha256
            FROM analytics.dataset_lineage_rows
            WHERE dataset_build_id = @id
            ORDER BY row_index
            """, tx.Connection, tx))
        {
            rowCmd.Parameters.AddWithValue("id", datasetBuildId);
            await using var reader = await rowCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var cpId = reader.GetGuid(1);
                var snapshotId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6);
                var creationId = reader.IsDBNull(7) ? (Guid?)null : reader.GetGuid(7);
                var completionId = reader.IsDBNull(8) ? (Guid?)null : reader.GetGuid(8);
                var flags = reader.GetFieldValue<string[]>(9);

                var prov = new DatasetRowProvenance(
                    RowIndex: reader.GetInt32(0),
                    SubjectType: reader.GetString(3),
                    SubjectKey: reader.GetString(4),
                    KnowledgeCheckpointId: cpId,
                    EventMembershipHash: cpMap.GetValueOrDefault(cpId, string.Empty),
                    AnchorEvents: new(snapshotId, creationId, completionId),
                    PredictionAtUtc: reader.GetDateTime(5),
                    FeatureContract: featureContract,
                    FeatureSchemaVersion: featureSchemaVersion,
                    LabelContract: labelContract,
                    LabelSchemaVersion: labelSchemaVersion,
                    QualityFlags: flags,
                    MissingnessStatus: reader.GetString(10),
                    Eligibility: new(reader.GetString(11), reader.GetBoolean(12), reader.GetString(13)),
                    RowContentHash: reader.GetString(14));

                persistedRows.Add(new PersistedRowRecord(reader.GetInt32(2), snapshotId, creationId, completionId, prov));
            }
        }

        var qualitySummary = JsonSerializer.Deserialize<DatasetQualitySummary>(qualityJson, CreationDelayJson.Options)!;
        var eligibilitySummary = JsonSerializer.Deserialize<DatasetEligibilitySummary>(eligibilityJson, CreationDelayJson.Options)!;

        var reconstructed = new DatasetLineageManifest(
            LineageContract: lineageContract,
            LineageSchemaVersion: lineageSchemaVersion,
            HashSpecVersion: hashSpec,
            DatasetBuildId: datasetBuildId,
            DatasetContractVersion: datasetContract,
            CreatedAtUtc: createdAtUtc,
            KnowledgeCheckpointId: pinnedCpId,
            PredictionAtUtc: predictionAtUtc,
            LabelCutoffAtUtc: labelCutoffAtUtc,
            SourceScope: new(scopeKind, workspaceKey, taskKey, scopeHash),
            ConsentEpoch: consentEpoch,
            EventSchemaVersion: eventSchemaVersion,
            ProjectionSchemaVersion: projectionSchemaVersion,
            FeatureContract: featureContract,
            FeatureSchemaVersion: featureSchemaVersion,
            LabelContract: labelContract,
            LabelSchemaVersion: labelSchemaVersion,
            BuilderVersion: builderVersion,
            SourceEventCount: sourceEventCount,
            SourceEventMembershipHash: membershipHash,
            SourcePayloadHash: payloadHash,
            RowCount: rowCount,
            DatasetContentHash: contentHash,
            QualitySummary: qualitySummary,
            EligibilitySummary: eligibilitySummary,
            Checkpoints: linkedCheckpoints.Select(c => new DatasetCheckpointProvenance(
                c.CheckpointId, c.TaskKey, c.PinnedCutoffUtc, c.PinnedConsentEpoch,
                c.PinnedEventCount, c.PinnedEventSetSha256, c.PayloadSha256)).ToArray(),
            RowProvenance: persistedRows.Select(r => r.Provenance).ToArray());

        return (PersistedLookupStatus.Found,
            new PersistedBuildRecord(expectedCpCount, signature, linkedCheckpoints.ToArray(), persistedRows.ToArray(), reconstructed));
    }

    private sealed record RawCheckpointMember(
        Guid EventId,
        string EventType,
        int SchemaVersion,
        string AggregateType,
        int AggregateId,
        DateTime OccurredAtUtc,
        Guid CorrelationId,
        Guid CausationId,
        long SourceSequenceNo,
        string SourceType,
        string SourceKey,
        string PayloadJson,
        DateTime AvailableAtUtc,
        bool HasValidReceipt,
        bool HasValidScope);

    private static async Task<RawCheckpointMember[]> ReadRawCheckpointMembersAsync(
        NpgsqlTransaction tx,
        KnowledgeCheckpoint checkpoint,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT e.event_id, e.event_type, e.schema_version, e.aggregate_type, e.aggregate_id,
                e.occurred_at_utc, e.correlation_id, e.causation_id, e.source_sequence_no,
                e.source_type, e.source_key, e.payload::text, availability.available_at_utc,
                r.disposition = 'delivered' AND r.source_sequence_no = e.source_sequence_no,
                EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
                    AND o.object_type = 'task' AND o.object_id = e.source_task_id AND o.qualifier = 'scope') AND
                (e.aggregate_type <> 'subtask' OR EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
                    AND o.object_type = 'subtask' AND o.object_id = e.aggregate_id AND o.qualifier = 'subject'))
            FROM analytics.knowledge_checkpoint_events m
            JOIN analytics.events e USING (event_id)
            JOIN analytics.event_availability availability USING (event_id)
            JOIN analytics.event_receipts r USING (event_id)
            WHERE m.checkpoint_id = @id AND e.source_task_id = @task
            LIMIT @limit
            """, tx.Connection, tx);
        cmd.Parameters.AddWithValue("id", checkpoint.CheckpointId);
        cmd.Parameters.AddWithValue("task", checkpoint.Scope.TaskId);
        cmd.Parameters.AddWithValue("limit", KnowledgeCheckpointStore.MaxEvents + 1);

        var items = new List<RawCheckpointMember>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(new RawCheckpointMember(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetDateTime(5),
                reader.GetGuid(6),
                reader.GetGuid(7),
                reader.GetInt64(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetString(11),
                reader.GetDateTime(12),
                reader.GetBoolean(13),
                reader.GetBoolean(14)));
        }
        return items.ToArray();
    }

    private sealed record BatchCheckpointRow(
        int RequesterUserId,
        int SourceTaskId,
        int? WorkspaceId,
        KnowledgeCheckpoint Checkpoint);

    private static async Task<(Dictionary<Guid, BatchCheckpointRow> Checkpoints, ILookup<Guid, RawCheckpointMember> Members)>
        ReadCheckpointsAndRawMembersBatchAsync(
            NpgsqlTransaction tx,
            LinkedCheckpointRecord[] linkedCheckpoints,
            CancellationToken ct)
    {
        if (linkedCheckpoints.Length == 0)
        {
            return ([], Array.Empty<(Guid Id, RawCheckpointMember Member)>().ToLookup(x => x.Id, x => x.Member));
        }

        var cpIds = linkedCheckpoints.Select(c => c.CheckpointId).ToArray();
        var checkpoints = new Dictionary<Guid, BatchCheckpointRow>(cpIds.Length);

        await using (var cpCmd = new NpgsqlCommand("""
            SELECT kc.checkpoint_id, kc.requester_user_id, kc.source_task_id, kc.workspace_id,
                kc.created_at_utc, kc.knowledge_cutoff_utc, kc.consent_epoch_sha256,
                kc.event_set_sha256, kc.content_sha256, kc.event_count,
                kc.event_schema_version, kc.projection_version, kc.has_source_task_snapshot
            FROM analytics.knowledge_checkpoints kc
            WHERE kc.checkpoint_id = ANY(@ids)
            """, tx.Connection, tx))
        {
            cpCmd.Parameters.AddWithValue("ids", cpIds);
            await using var reader = await cpCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetGuid(0);
                var reqUser = reader.GetInt32(1);
                var srcTask = reader.GetInt32(2);
                var ws = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3);
                var cp = new KnowledgeCheckpoint(
                    id,
                    reader.GetDateTime(4),
                    reader.GetDateTime(5),
                    new KnowledgeScope(reqUser, srcTask, ws),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.GetInt32(9),
                    reader.GetInt32(10),
                    reader.GetInt32(11),
                    reader.GetBoolean(12));
                checkpoints[id] = new BatchCheckpointRow(reqUser, srcTask, ws, cp);
            }
        }

        var members = new List<(Guid CheckpointId, RawCheckpointMember Member)>();
        await using (var memCmd = new NpgsqlCommand("""
            SELECT m.checkpoint_id, e.event_id, e.event_type, e.schema_version, e.aggregate_type, e.aggregate_id,
                e.occurred_at_utc, e.correlation_id, e.causation_id, e.source_sequence_no,
                e.source_type, e.source_key, e.payload::text, availability.available_at_utc,
                r.disposition = 'delivered' AND r.source_sequence_no = e.source_sequence_no,
                EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
                    AND o.object_type = 'task' AND o.object_id = e.source_task_id AND o.qualifier = 'scope') AND
                (e.aggregate_type <> 'subtask' OR EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
                    AND o.object_type = 'subtask' AND o.object_id = e.aggregate_id AND o.qualifier = 'subject'))
            FROM analytics.knowledge_checkpoint_events m
            JOIN analytics.knowledge_checkpoints kc USING (checkpoint_id)
            JOIN analytics.events e ON e.event_id = m.event_id AND e.source_task_id = kc.source_task_id
            JOIN analytics.event_availability availability ON availability.event_id = m.event_id
            JOIN analytics.event_receipts r ON r.event_id = m.event_id
            WHERE m.checkpoint_id = ANY(@ids)
            LIMIT @limit
            """, tx.Connection, tx))
        {
            memCmd.Parameters.AddWithValue("ids", cpIds);
            memCmd.Parameters.AddWithValue("limit", CreationDelayDataset.MaxEvents + 1);
            await using var reader = await memCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                members.Add((reader.GetGuid(0), new RawCheckpointMember(
                    reader.GetGuid(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    reader.GetInt32(5),
                    reader.GetDateTime(6),
                    reader.GetGuid(7),
                    reader.GetGuid(8),
                    reader.GetInt64(9),
                    reader.GetString(10),
                    reader.GetString(11),
                    reader.GetString(12),
                    reader.GetDateTime(13),
                    reader.GetBoolean(14),
                    reader.GetBoolean(15))));
            }
        }

        return (checkpoints, members.ToLookup(x => x.CheckpointId, x => x.Member));
    }

    private static async Task<bool> AllRowAnchorEventsPresentAsync(
        NpgsqlTransaction tx,
        PersistedRowRecord[] rows,
        CancellationToken ct)
    {
        var anchorIds = rows
            .SelectMany(r => new[] { r.SnapshotEventId, r.CreationEventId, r.CompletionEventId })
            .OfType<Guid>()
            .Distinct()
            .ToArray();

        if (anchorIds.Length == 0) return true;

        await using var cmd = new NpgsqlCommand("""
            SELECT count(*)::int FROM analytics.events WHERE event_id = ANY(@ids)
            """, tx.Connection, tx);
        cmd.Parameters.AddWithValue("ids", anchorIds);
        var count = (int)(await cmd.ExecuteScalarAsync(ct))!;
        return count == anchorIds.Length;
    }

    private static DatasetLineageVerificationResult FailResult(
        Guid? buildId,
        string? datasetContract,
        Guid? checkpointId,
        string? contentHash,
        int? rowCount,
        string status,
        string reason,
        DatasetVerificationChecks checks) =>
        new(
            LineageContract: DatasetLineageVersions.Contract,
            LineageSchemaVersion: DatasetLineageVersions.SchemaVersion,
            DatasetBuildId: buildId,
            DatasetContractVersion: datasetContract,
            KnowledgeCheckpointId: checkpointId,
            DatasetContentHash: contentHash,
            RecomputedContentHash: null,
            RowCount: rowCount,
            RecomputedRowCount: null,
            VerificationStatus: status,
            InvalidationReason: reason,
            Checks: checks);

    private static DatasetLineageVerificationResult WithoutUnverifiedEvidence(DatasetLineageVerificationResult result) =>
        result.IsVerified ? result : result with
        {
            DatasetContractVersion = null,
            KnowledgeCheckpointId = null,
            DatasetContentHash = null,
            RecomputedContentHash = null,
            RowCount = null,
            RecomputedRowCount = null
        };

    private static void ValidateScopeFormat(CreationDelayScope scope)
    {
        if (scope.RequesterUserId <= 0 || scope.WorkspaceId is <= 0 || scope.TaskId is <= 0)
            throw new ArgumentException("Positive requester, workspace, and task identifiers are required.");
    }
}
