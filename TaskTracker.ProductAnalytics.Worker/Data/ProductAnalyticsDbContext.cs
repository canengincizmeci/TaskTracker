using Microsoft.EntityFrameworkCore;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker.Data;

public sealed class ProductAnalyticsDbContext(DbContextOptions<ProductAnalyticsDbContext> options)
    : DbContext(options)
{
    public DbSet<ProductAnalyticsEventReceipt> EventReceipts => Set<ProductAnalyticsEventReceipt>();
    public DbSet<ProductAnalyticsEvent> Events => Set<ProductAnalyticsEvent>();
    public DbSet<ProductAnalyticsSecurityAuditEvent> SecurityAuditEvents => Set<ProductAnalyticsSecurityAuditEvent>();
    public DbSet<ProductAnalyticsSession> Sessions => Set<ProductAnalyticsSession>();
    public DbSet<ProductAnalyticsDailyMetric> DailyMetrics => Set<ProductAnalyticsDailyMetric>();
    public DbSet<ProductAnalyticsRetentionRun> RetentionRuns => Set<ProductAnalyticsRetentionRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("product_analytics");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ProductAnalyticsDbContext).Assembly);
    }
}
