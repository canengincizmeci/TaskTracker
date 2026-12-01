using Npgsql;

namespace TaskTracker.Analytics.Worker;

public enum CircuitState { Closed, Open, HalfOpen }

public sealed class TargetCircuit(WorkerOptions options)
{
    private readonly object gate = new();
    private CircuitState state = CircuitState.HalfOpen;
    private long retryAt;
    private int failures;

    public CircuitState State { get { lock (gate) return state; } }

    public bool BeginProbe()
    {
        lock (gate)
        {
            if (state != CircuitState.Open || Environment.TickCount64 < retryAt)
                return false;
            state = CircuitState.HalfOpen;
            return true;
        }
    }

    public void Open()
    {
        lock (gate)
        {
            if (state == CircuitState.Open) return;
            var seconds = Math.Min(Math.Max(options.RecoveryIntervalSeconds, options.MaxRetrySeconds),
                options.RecoveryIntervalSeconds * Math.Pow(2, Math.Min(failures++, 18)) * (1 + Random.Shared.NextDouble() * .25));
            retryAt = Environment.TickCount64 + (long)(seconds * 1000);
            state = CircuitState.Open;
        }
    }

    public void Close()
    {
        lock (gate)
        {
            state = CircuitState.Closed;
            failures = 0;
        }
    }
}

internal sealed class TargetUnavailableException(Exception cause) : Exception("Analytics target unavailable.", cause)
{
    internal static bool IsConnectionFailure(Exception exception) => exception switch
    {
        PostgresException pg => pg.SqlState.StartsWith("08", StringComparison.Ordinal) ||
            pg.SqlState is "57P01" or "57P02" or "57P03" or "53300" or "3D000",
        NpgsqlException { InnerException: not TimeoutException } npgsql => npgsql.IsTransient,
        _ => false
    };
}

internal sealed class TargetSchemaException(Exception? cause = null)
    : InvalidOperationException("The analytics database is not configured.", cause)
{
    internal static bool IsSchemaFailure(PostgresException exception) =>
        exception.SqlState is "42P01" or "42703" or "3F000" or "42501";
}
