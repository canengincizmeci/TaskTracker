using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TaskTracker.ProductAnalytics.Worker.Data;

public sealed class ProductAnalyticsDbContextFactory : IDesignTimeDbContextFactory<ProductAnalyticsDbContext>
{
    public ProductAnalyticsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__ProductAnalyticsPostgreSql");
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = "Host=localhost;Port=5432;Database=tasktracker_product_analytics;Username=postgres;Password=postgres";

        var optionsBuilder = new DbContextOptionsBuilder<ProductAnalyticsDbContext>();
        optionsBuilder.UseNpgsql(
            connectionString,
            npgsql =>
            {
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "product_analytics");
                npgsql.MigrationsAssembly(typeof(ProductAnalyticsDbContext).Assembly.FullName);
            });

        return new ProductAnalyticsDbContext(optionsBuilder.Options);
    }
}
