using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace TaskTracker.Analytics.Worker;

public sealed class AnalyticsWorker(OutboxStore source, EventDelivery delivery, WorkerTelemetry telemetry,
    IOptions<WorkerOptions> settings, ILogger<AnalyticsWorker> logger) : BackgroundService
{
    private const int TaskGroupLimit = 8;
    private readonly WorkerOptions options = settings.Value;
    private readonly TargetCircuit circuit = new(settings.Value);
    private readonly CancellationTokenSource forceStop = new();
    private readonly Guid owner = Guid.NewGuid();

    private sealed class LeaseWindow(long initialDeadline)
    {
        private long deadline = initialDeadline;
        public bool IsCurrent => Environment.TickCount64 < Interlocked.Read(ref deadline);
        public void Confirm(long expiresAt) => Interlocked.Exchange(ref deadline, expiresAt);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Analytics worker {LeaseOwner} started with {Concurrency} delivery slots", owner, options.Concurrency);
        var refreshAt = DateTime.MinValue;
        var cleanupAt = DateTime.MinValue;
        var sourceFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMilliseconds(options.PollMilliseconds);
            try
            {
                var now = DateTime.UtcNow;
                if (now >= refreshAt)
                {
                    refreshAt = now.AddSeconds(options.MetricsIntervalSeconds);
                    await RefreshBacklogAsync(stoppingToken);
                }
                if (now >= cleanupAt)
                {
                    cleanupAt = now.AddSeconds(options.CleanupIntervalSeconds);
                    await CleanupAsync(stoppingToken);
                }

                if (await TargetReadyForClaimAsync(stoppingToken))
                {
                    var leaseStarted = Environment.TickCount64;
                    var events = await source.ClaimAsync(owner, options.BatchSize, stoppingToken);
                    sourceFailures = 0;
                    if (events.Count > 0)
                    {
                        telemetry.RecordClaim(events.Count);
                        if (await ProcessClaimAsync(events, leaseStarted, stoppingToken))
                            delay = TimeSpan.Zero;
                        else
                            delay = options.RetryDelay(++sourceFailures, Random.Shared.NextDouble());
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                delay = options.RetryDelay(++sourceFailures, Random.Shared.NextDouble());
                logger.LogWarning("Analytics source poll failed with {FailureCode}. Retrying in {DelayMilliseconds} ms",
                    FailureCode(ex), delay.TotalMilliseconds);
            }

            if (!stoppingToken.IsCancellationRequested)
                await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task<bool> TargetReadyForClaimAsync(CancellationToken ct)
    {
        if (circuit.State == CircuitState.Closed) return true;
        if (circuit.State == CircuitState.Open && !circuit.BeginProbe()) return false;

        telemetry.SetCircuit(circuit.State);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(5, options.ProcessingTimeoutSeconds)));
        try
        {
            await delivery.CheckTargetAsync(timeout.Token);
            circuit.Close();
            telemetry.SetCircuit(circuit.State);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            OpenCircuit(FailureCode(ex));
            return false;
        }
    }

    private async Task<bool> ProcessClaimAsync(IReadOnlyList<ClaimedEvent> items, long leaseStarted, CancellationToken claimStop)
    {
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(forceStop.Token);
        using var mutationGate = new SemaphoreSlim(1);
        var leaseWindow = new LeaseWindow(leaseStarted + options.LeaseSeconds * 1000L);
        var owned = new ConcurrentDictionary<Guid, ClaimedEvent>(items.ToDictionary(x => x.EventId));
        var renewal = RenewUntilDoneAsync(owned, leaseWindow, mutationGate, batch);
        try
        {
            // Purges take precedence within the claim. Each normal group keeps one target task lock and source snapshot.
            var purges = items.Where(x => x.IsPriorityPurge).GroupBy(x => x.AggregateId).Select(g => g.Chunk(1));
            await ProcessGroupsAsync(purges, owned, leaseWindow, mutationGate, claimStop, batch.Token);
            var groups = items.Where(x => !x.IsPriorityPurge).GroupBy(x => x.AggregateType switch
            {
                "task" => x.AggregateId,
                "subtask" => TryGetParent(x),
                _ => 0
            }).Select(g => g.Chunk(g.Key == 0 ? 1 : TaskGroupLimit));
            await ProcessGroupsAsync(groups, owned, leaseWindow, mutationGate, claimStop, batch.Token);
        }
        catch (OperationCanceledException) when (batch.IsCancellationRequested) { }
        finally
        {
            var lostRenewal = batch.IsCancellationRequested && !forceStop.IsCancellationRequested;
            await batch.CancelAsync();
            await renewal;
            var unstarted = owned.Values.ToArray();
            if (unstarted.Length > 0 && !lostRenewal && !forceStop.IsCancellationRequested)
                await DeferSafelyAsync(unstarted, circuit.State == CircuitState.Open ? "target_unavailable"
                    : claimStop.IsCancellationRequested ? "worker_stopping" : "lease_window_elapsed");
        }
        return !forceStop.IsCancellationRequested && await renewal;
    }

    private Task ProcessGroupsAsync(IEnumerable<IEnumerable<ClaimedEvent[]>> tasks, ConcurrentDictionary<Guid, ClaimedEvent> owned,
        LeaseWindow leaseWindow, SemaphoreSlim mutationGate, CancellationToken claimStop, CancellationToken batchToken) =>
        Parallel.ForEachAsync(tasks, new ParallelOptions { MaxDegreeOfParallelism = options.Concurrency, CancellationToken = batchToken },
            async (groups, ct) =>
            {
                foreach (var group in groups)
                {
                    if (claimStop.IsCancellationRequested || circuit.State == CircuitState.Open || !leaseWindow.IsCurrent) return;
                    ct.ThrowIfCancellationRequested();
                    var active = group.Where(item => owned.ContainsKey(item.EventId)).ToArray();
                    if (active.Length == 0) continue;
                    try { await ProcessGroupAsync(active, mutationGate, ct); }
                    finally
                    {
                        foreach (var item in active) owned.TryRemove(item.EventId, out _);
                    }
                }
            });

    private async Task<bool> RenewUntilDoneAsync(ConcurrentDictionary<Guid, ClaimedEvent> owned,
        LeaseWindow leaseWindow, SemaphoreSlim mutationGate, CancellationTokenSource batch)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.LeaseSeconds / 3.0));
            while (await timer.WaitForNextTickAsync(batch.Token))
            {
                await mutationGate.WaitAsync(batch.Token);
                try
                {
                    var items = owned.Values.ToArray();
                    if (items.Length == 0) return true;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(batch.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.LeaseSeconds / 4.0, .25, 3)));
                    // Measure from before the database call as a conservative bound on the server lease.
                    var leaseStarted = Environment.TickCount64;
                    var renewed = await source.RenewAsync(items, timeout.Token);
                    foreach (var item in items)
                        if (!renewed.Contains(item.EventId)) owned.TryRemove(item.EventId, out _);
                    leaseWindow.Confirm(leaseStarted + options.LeaseSeconds * 1000L);
                }
                finally { mutationGate.Release(); }
            }
        }
        catch (OperationCanceledException) when (batch.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning("Analytics lease renewal failed with {FailureCode}; unconfirmed leases will recover", FailureCode(ex));
            await batch.CancelAsync();
            return false;
        }
        return true;
    }

    private static int TryGetParent(ClaimedEvent item)
    {
        try { return SafeEvent.Parse(item).TaskId; }
        catch (InvalidAnalyticsEventException) { return 0; }
    }

    private async Task RefreshBacklogAsync(CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            telemetry.SetBacklog(await source.ReadBacklogAsync(deadline.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Analytics backlog sampling failed with {FailureCode}", FailureCode(ex));
        }
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            telemetry.RecordCleanup(await source.CleanupAsync(deadline.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Analytics retention cleanup failed with {FailureCode}", FailureCode(ex));
        }
    }

    public async ValueTask ProcessOneAsync(ClaimedEvent item, CancellationToken stoppingToken)
    {
        using var mutationGate = new SemaphoreSlim(1);
        await ProcessGroupAsync([item], mutationGate, stoppingToken);
    }

    private async Task ProcessGroupAsync(ClaimedEvent[] items, SemaphoreSlim mutationGate, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        DeliveryResult[] results;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(options.ProcessingTimeoutSeconds));
            results = await delivery.ProcessBatchAsync(items, deadline.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var code = FailureCode(ex);
            if (ex is TargetUnavailableException or TargetSchemaException)
            {
                OpenCircuit(code);
                await DeferSafelyAsync(items, code, mutationGate);
            }
            else if ((ex is SourceConsentUnavailableException { InnerException: NpgsqlException sourceError } && sourceError.IsTransient) ||
                     (ex is NpgsqlException sourceException && TargetUnavailableException.IsConnectionFailure(sourceException)))
            {
                await DeferSafelyAsync(items, "source_unavailable", mutationGate);
            }
            else if (items.Length > 1)
            {
                // A malformed event or row-specific failure must not spend the other events' attempts.
                foreach (var item in items)
                {
                    if (circuit.State == CircuitState.Open)
                        await DeferSafelyAsync([item], "target_unavailable", mutationGate);
                    else
                        await ProcessGroupAsync([item], mutationGate, ct);
                }
            }
            else
            {
                await FailSafelyAsync(items[0], ex, code, timer, mutationGate);
            }
            return;
        }

        // Once the target transaction returns, settlement gets its own deadline even during shutdown.
        using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await mutationGate.WaitAsync(settlement.Token);
            try
            {
                var completed = new List<ClaimedEvent>(items.Length);
                var suppressed = new List<bool>(items.Length);
                for (var i = 0; i < items.Length; i++)
                {
                    if (results[i].Outcome == DeliveryOutcome.AwaitingConsent) continue;
                    completed.Add(items[i]);
                    suppressed.Add(results[i].Outcome == DeliveryOutcome.Suppressed);
                }
                var settled = completed.Count == 0 ? [] : await source.CompleteBatchAsync(completed, suppressed.ToArray(), settlement.Token);
                for (var i = 0; i < items.Length; i++)
                {
                    var item = items[i];
                    var result = results[i];
                    var accepted = result.Outcome == DeliveryOutcome.AwaitingConsent
                        ? await source.HoldForConsentAsync(item, result.TaskId, result.ObservedTransitions,
                            item.OccurredAtUtc.Add(options.ConsentRetentionWindow), settlement.Token)
                        : settled.Contains(item.EventId);
                    telemetry.Record(accepted ? result.Outcome.ToString() : "lease_lost", timer.Elapsed, item.OccurredAtUtc);
                }
            }
            finally { mutationGate.Release(); }
        }
        catch (Exception)
        {
            foreach (var item in items) LogUncertainSettlement(item, timer);
        }
    }

    private async Task FailSafelyAsync(ClaimedEvent item, Exception exception, string code, Stopwatch timer, SemaphoreSlim mutationGate)
    {
        using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await mutationGate.WaitAsync(settlement.Token);
            string? next;
            try
            {
                next = await source.FailAsync(item, code, exception is InvalidAnalyticsEventException ||
                    exception is PostgresException pg && (pg.SqlState.StartsWith("22") || pg.SqlState.StartsWith("23")), settlement.Token);
            }
            finally { mutationGate.Release(); }
            telemetry.Record(next ?? "lease_lost", timer.Elapsed, item.OccurredAtUtc);
            logger.LogWarning("Analytics event {EventId} attempt {Attempt} ended as {State} with {FailureCode}",
                item.EventId, item.AttemptCount, next ?? "lease_lost", code);
        }
        catch (Exception) { LogUncertainSettlement(item, timer); }
    }

    private async Task DeferSafelyAsync(ClaimedEvent[] items, string code, SemaphoreSlim? mutationGate = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (mutationGate is not null) await mutationGate.WaitAsync(timeout.Token);
            try { await source.DeferAsync(items, code, timeout.Token); }
            finally { mutationGate?.Release(); }
        }
        catch (Exception) { logger.LogWarning("Analytics leases could not be released for {FailureCode}; expiry will recover them", code); }
    }

    private void OpenCircuit(string reason)
    {
        circuit.Open();
        telemetry.SetCircuit(circuit.State);
        logger.LogWarning("Analytics target circuit open with {FailureCode}", reason);
    }

    private void LogUncertainSettlement(ClaimedEvent item, Stopwatch timer)
    {
        telemetry.Record("settlement_uncertain", timer.Elapsed, item.OccurredAtUtc);
        logger.LogWarning("Analytics event {EventId} could not settle attempt {Attempt}. Lease recovery will retry it",
            item.EventId, item.AttemptCount);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        forceStop.CancelAfter(TimeSpan.FromSeconds(options.ShutdownGraceSeconds));
        using var registration = cancellationToken.Register(forceStop.Cancel);
        await base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        base.Dispose();
        forceStop.Dispose();
    }

    private static string FailureCode(Exception exception) => exception switch
    {
        InvalidAnalyticsEventException invalid => invalid.Code,
        TargetUnavailableException => "target_unavailable",
        TargetSchemaException => "target_schema_invalid",
        SourceConsentUnavailableException => "source_query_failed",
        PostgresException postgres => $"postgres_{postgres.SqlState}",
        NpgsqlException => "database_unavailable",
        OperationCanceledException or TimeoutException => "processing_timeout",
        _ => "processing_error"
    };
}
