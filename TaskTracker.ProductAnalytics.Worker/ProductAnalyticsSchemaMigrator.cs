using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.ProductAnalytics.Worker.Data;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsSchemaMigrator(NpgsqlDataSource dataSource)
{
    public ProductAnalyticsDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ProductAnalyticsDbContext>()
            .UseNpgsql(
                dataSource,
                npgsql =>
                {
                    npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "product_analytics");
                    npgsql.MigrationsAssembly(typeof(ProductAnalyticsDbContext).Assembly.FullName);
                })
            .Options;

        return new ProductAnalyticsDbContext(options);
    }

    public async Task EnsureIsolatedDatabaseAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT (
                to_regclass('public."TaskRequests"') IS NOT NULL
                OR to_regclass('analytics.events') IS NOT NULL
            )
            """,
            conn);

        var isShared = Convert.ToBoolean(await cmd.ExecuteScalarAsync(cancellationToken));
        if (isShared)
        {
            throw new InvalidOperationException(
                "Product analytics database must be isolated from operational TaskTracker and ML Analytics databases.");
        }
    }

    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        await EnsureIsolatedDatabaseAsync(cancellationToken);
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync(cancellationToken);
    }

    public async Task VerifyAsync(CancellationToken cancellationToken = default)
    {
        await EnsureIsolatedDatabaseAsync(cancellationToken);
        await using var db = CreateDbContext();

        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (applied.Count == 0 || pending.Count > 0)
        {
            throw new InvalidOperationException(
                $"Product analytics database schema is not up to date (applied: {applied.Count}, pending: {pending.Count}).");
        }
    }
}
