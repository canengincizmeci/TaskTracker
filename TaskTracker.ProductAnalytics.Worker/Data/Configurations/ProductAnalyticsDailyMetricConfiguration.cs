using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker.Data.Configurations;

public sealed class ProductAnalyticsDailyMetricConfiguration : IEntityTypeConfiguration<ProductAnalyticsDailyMetric>
{
    public void Configure(EntityTypeBuilder<ProductAnalyticsDailyMetric> builder)
    {
        builder.ToTable("daily_metrics", "product_analytics");
        builder.HasKey(x => new { x.MetricDate, x.Stream, x.EventType, x.DimensionKey });

        builder.Property(x => x.MetricDate).HasColumnName("metric_date").HasColumnType("date").IsRequired();
        builder.Property(x => x.Stream).HasColumnName("stream").HasMaxLength(32).IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(64).IsRequired();
        builder.Property(x => x.DimensionKey)
            .HasColumnName("dimension_key")
            .HasMaxLength(128)
            .HasDefaultValue("")
            .IsRequired();
        builder.Property(x => x.EventCount).HasColumnName("event_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.ErrorCount).HasColumnName("error_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();
    }
}
