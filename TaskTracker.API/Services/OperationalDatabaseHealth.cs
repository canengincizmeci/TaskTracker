using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TaskTracker.Core.DataAccess;

namespace TaskTracker.API.Services;

internal sealed class OperationalDatabaseHealth(TaskTrackerDbContext database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlRawAsync("""SELECT "Id" FROM "SubTaskAssignments" LIMIT 0""", cancellationToken);
        return HealthCheckResult.Healthy();
    }
}
