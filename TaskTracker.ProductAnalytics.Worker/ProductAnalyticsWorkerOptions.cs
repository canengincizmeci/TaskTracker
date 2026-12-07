namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsWorkerOptions
{
    public const string SectionName = "ProductAnalyticsWorker";

    public string Exchange { get; set; } = "tasktracker.product_analytics";
    public string RoutingKey { get; set; } = "product.analytics.event.v1";
    public string Queue { get; set; } = "tasktracker.product_analytics.ingest.v1";
    public string DeadLetterExchange { get; set; } = "tasktracker.product_analytics.dead";
    public string DeadLetterQueue { get; set; } = "tasktracker.product_analytics.dlq";
    public string HealthUrl { get; set; } = "http://127.0.0.1:9189";
    public int BatchSize { get; set; } = 32;
    public int PollIntervalMs { get; set; } = 500;
    public int LeaseSeconds { get; set; } = 60;
    public int MaxPublishAttempts { get; set; } = 8;
    public int MaxConsumeAttempts { get; set; } = 5;
    public int PrefetchCount { get; set; } = 16;
    public int RawRetentionDays { get; set; } = 0; // 0 = disabled until legal TTL approved
}
