using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsReadiness(
    [FromKeyedServices("operational")] NpgsqlDataSource operationalDb,
    ProductAnalyticsSchemaMigrator migrator) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var conn = await operationalDb.OpenConnectionAsync(cancellationToken);
            await using var cmd = new NpgsqlCommand("SELECT 1", conn);
            await cmd.ExecuteScalarAsync(cancellationToken);

            await migrator.VerifyAsync(cancellationToken);
            return HealthCheckResult.Healthy("Operational outbox and Product Analytics database are ready.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Product Analytics worker dependencies are unavailable.", ex);
        }
    }
}
