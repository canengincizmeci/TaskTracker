using System.Diagnostics.Metrics;

namespace TaskTracker.Messaging.Worker;

public sealed class MessagingMetrics : IDisposable
{
    private readonly Meter meter = new("TaskTracker.Messaging");
    private long pending;
    private double oldestSeconds;
    private int consumerReady;
    public bool ConsumerReady => Volatile.Read(ref consumerReady) != 0;
    public void SetConsumerReady(bool ready) => Volatile.Write(ref consumerReady, ready ? 1 : 0);
    public Histogram<double> PublishDuration { get; }
    public Histogram<double> ProcessingDuration { get; }
    public Histogram<double> SmtpDuration { get; }
    public Counter<long> PublishFailures { get; }
    public Counter<long> Retries { get; }
    public Counter<long> DeadLetters { get; }

    public MessagingMetrics()
    {
        meter.CreateObservableGauge("outbox.pending", () => Interlocked.Read(ref pending));
        meter.CreateObservableGauge("outbox.oldest_pending_age", () => Volatile.Read(ref oldestSeconds), "s");
        PublishDuration = meter.CreateHistogram<double>("outbox.publish.duration", "ms");
        ProcessingDuration = meter.CreateHistogram<double>("invitation.consumer.duration", "ms");
        SmtpDuration = meter.CreateHistogram<double>("invitation.smtp.duration", "ms");
        PublishFailures = meter.CreateCounter<long>("outbox.publish.failures");
        Retries = meter.CreateCounter<long>("invitation.smtp.retries");
        DeadLetters = meter.CreateCounter<long>("invitation.dead_letter_requests");
    }

    public void ObserveBacklog((long Count, double OldestSeconds) backlog)
    {
        Interlocked.Exchange(ref pending, backlog.Count);
        Volatile.Write(ref oldestSeconds, backlog.OldestSeconds);
    }

    public void Dispose() => meter.Dispose();
}
