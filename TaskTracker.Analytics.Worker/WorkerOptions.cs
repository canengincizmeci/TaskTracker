using System.ComponentModel.DataAnnotations;
using Npgsql;

namespace TaskTracker.Analytics.Worker;

public sealed class WorkerOptions
{
    [Range(1, 1000)] public int BatchSize { get; init; } = 32;
    [Range(1, 128)] public int Concurrency { get; init; } = 4;
    [Range(2, 3600)] public int LeaseSeconds { get; init; } = 90;
    [Range(1, 3599)] public int ProcessingTimeoutSeconds { get; init; } = 30;
    [Range(1, 100)] public int MaxAttempts { get; init; } = 8;
    [Range(1, 3600)] public int BaseRetrySeconds { get; init; } = 2;
    [Range(1, 86400)] public int MaxRetrySeconds { get; init; } = 300;
    [Range(100, 60000)] public int PollMilliseconds { get; init; } = 1000;
    [Range(1, 300)] public int MetricsIntervalSeconds { get; init; } = 15;
    [Range(1, 720)] public int ConsentWaitHours { get; init; } = 168;
    [Range(1, 300)] public int RecoveryIntervalSeconds { get; init; } = 5;
    [Range(1, 300)] public int ShutdownGraceSeconds { get; init; } = 20;
    [Range(0, 3650)] public int DeliveredRetentionDays { get; init; } = 30;
    [Range(0, 3650)] public int SuppressedRetentionDays { get; init; } = 30;
    [Range(1, 1000)] public int CleanupBatchSize { get; init; } = 250;
    [Range(1, 3600)] public int CleanupIntervalSeconds { get; init; } = 60;
    [Range(4, 256)] public int SourcePoolSize { get; init; } = 12;
    [Range(4, 256)] public int TargetPoolSize { get; init; } = 12;

    public TimeSpan ConsentRetentionWindow => TimeSpan.FromHours(ConsentWaitHours);

    public TimeSpan RetryDelay(int attempt, double jitter)
    {
        var seconds = Math.Min(MaxRetrySeconds, BaseRetrySeconds * Math.Pow(2, Math.Clamp(attempt - 1, 0, 30)));
        return TimeSpan.FromSeconds(Math.Min(MaxRetrySeconds, seconds * (1 + jitter * .25)));
    }
}

public sealed class WorkerConnections : IDisposable, IAsyncDisposable
{
    public NpgsqlDataSource Source { get; }
    public NpgsqlDataSource Target { get; }

    public WorkerConnections(string source, string target, WorkerOptions? options = null)
    {
        var sourceSettings = Parse(source);
        var targetSettings = Parse(target);
        if (string.Equals(sourceSettings.Host, targetSettings.Host, StringComparison.OrdinalIgnoreCase) &&
            sourceSettings.Port == targetSettings.Port && sourceSettings.Database == targetSettings.Database)
            throw new InvalidOperationException("The analytics destination must be a separate database.");

        if (options is not null)
        {
            sourceSettings.MaxPoolSize = options.SourcePoolSize;
            targetSettings.MaxPoolSize = options.TargetPoolSize;
        }
        Source = NpgsqlDataSource.Create(sourceSettings.ConnectionString);
        Target = NpgsqlDataSource.Create(targetSettings.ConnectionString);
    }

    private static NpgsqlConnectionStringBuilder Parse(string connection)
    {
        NpgsqlConnectionStringBuilder settings;
        try { settings = new(connection); }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new InvalidOperationException("An analytics worker connection string is invalid.");
        }
        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Database))
            throw new InvalidOperationException("Both analytics worker connections require an explicit host and database.");
        return settings;
    }

    public void Dispose()
    {
        Target.Dispose();
        Source.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await Target.DisposeAsync();
        await Source.DisposeAsync();
    }
}
