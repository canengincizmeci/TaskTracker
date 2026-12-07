using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker.Data.Configurations;

public sealed class ProductAnalyticsRetentionRunConfiguration : IEntityTypeConfiguration<ProductAnalyticsRetentionRun>
{
    public void Configure(EntityTypeBuilder<ProductAnalyticsRetentionRun> builder)
    {
        builder.ToTable("retention_runs", "product_analytics");
        builder.HasKey(x => x.RunId);

        builder.Property(x => x.RunId).HasColumnName("run_id").ValueGeneratedNever();
        builder.Property(x => x.ExecutedAtUtc)
            .HasColumnName("executed_at_utc")
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("NOW()")
            .IsRequired();
        builder.Property(x => x.DeletedRawEvents).HasColumnName("deleted_raw_events").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(256);
    }
}
