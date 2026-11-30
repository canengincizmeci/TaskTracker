namespace TaskTracker.Analytics.Worker;

public sealed class EventDelivery(SourceConsent consent, AnalyticsStore analytics)
{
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
