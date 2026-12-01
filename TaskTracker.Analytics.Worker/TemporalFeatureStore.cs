using System.Diagnostics;

namespace TaskTracker.Analytics.Worker;

public sealed class TemporalFeatureStore(KnowledgeCheckpointStore checkpoints)
{
    private static readonly ActivitySource Diagnostics = new("TaskTracker.Analytics.TemporalFeatures");

    public async Task<TemporalFeatureSet> ReadAsync(KnowledgeScope scope, Guid checkpointId,
        DateTime? predictionAtUtc = null, CancellationToken ct = default)
    {
        EventPrefix prefix;
        Dictionary<(string Subject, int Activity), ProcessActivityEvidence> evidence;
        using (Diagnostics.StartActivity("checkpoint_verification"))
            (prefix, evidence) = await checkpoints.ReadVerifiedAsync(scope, checkpointId, predictionAtUtc,
                ProcessProjectionStore.ReadActivityEvidenceAsync, ct);

        ct.ThrowIfCancellationRequested();
        ProcessProjection projection;
        using (Diagnostics.StartActivity("process_projection"))
            projection = ProcessProjectionReducer.Build(prefix, evidence);

        using (Diagnostics.StartActivity("temporal_feature_extraction"))
            return TemporalFeatureBuilder.Build(prefix, projection);
    }
}
