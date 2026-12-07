namespace TaskTracker.Analytics.Worker;

public sealed class EventDelivery(SourceConsent consent, AnalyticsStore analytics)
{
    internal Task CheckTargetAsync(CancellationToken ct) => analytics.CheckAsync(ct);

    internal async Task<DeliveryResult[]> ProcessBatchAsync(IReadOnlyList<ClaimedEvent> items, CancellationToken ct)
    {
        if (items.Count == 1) return [await ProcessDetailedAsync(items[0], ct)];
        var safe = items.Select(SafeEvent.Parse).ToArray();
        return await analytics.DeliverBatchAsync(safe, token => consent.EvaluateBatchAsync(safe, token), ct);
    }

    public async Task<DeliveryOutcome> ProcessAsync(ClaimedEvent item, CancellationToken ct) =>
        (await ProcessDetailedAsync(item, ct)).Outcome;

    public async Task<DeliveryResult> ProcessDetailedAsync(ClaimedEvent item, CancellationToken ct)
    {
        var safe = SafeEvent.Parse(item);
        // Workspace membership is an access boundary. It provides no task-level ML consent for workspace audit data.
        if (safe.IsWorkspace) return new(DeliveryOutcome.Suppressed);
        if (item.IsRevocation)
        {
            await consent.VerifyRevocationAsync(safe, ct);
            return new(await analytics.RevokeAsync(safe, ct), safe.TaskId);
        }

        if (item.EventType == ClaimedEvent.ParticipationRevoked)
        {
            var (assignmentId, submissionIds) = await consent.VerifyParticipationRevocationAsync(safe, ct);
            return new(await analytics.RevokeParticipationAsync(safe, assignmentId, submissionIds, ct), safe.TaskId);
        }

        if (item.EventType == ClaimedEvent.ParticipantRemoved)
        {
            // Removing a contributor invalidates the task's collaborative consent and requires a durable purge receipt;
            // removing a view-only non-contributor leaves the owner's solo task intact.
            if (await consent.IsContributorRemovalAsync(safe, ct))
                return new(await analytics.RevokeAsync(safe, ct), safe.TaskId);
            return new(DeliveryOutcome.Suppressed, safe.TaskId);
        }

        return await analytics.DeliverWithEvaluationAsync(safe, token => consent.EvaluateAsync(safe, token), ct);
    }
}
