using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace TaskTracker.Messaging.Worker;

internal sealed class MessagingReadiness(NpgsqlDataSource database, MessagingMetrics metrics) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        if (!metrics.ConsumerReady) return HealthCheckResult.Unhealthy("Invitation consumer unavailable.");
        await using var probe = database.CreateCommand("""SELECT "Id" FROM "BusinessOutboxMessages" LIMIT 0""");
        probe.CommandTimeout = 2;
        await probe.ExecuteNonQueryAsync(cancellationToken);
        return HealthCheckResult.Healthy();
    }
}
