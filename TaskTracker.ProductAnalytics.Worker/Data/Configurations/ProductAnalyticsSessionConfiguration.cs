using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker.Data.Configurations;

public sealed class ProductAnalyticsSessionConfiguration : IEntityTypeConfiguration<ProductAnalyticsSession>
{
    public void Configure(EntityTypeBuilder<ProductAnalyticsSession> builder)
    {
        builder.ToTable("sessions", "product_analytics");
        builder.HasKey(x => x.SessionPseudonym);

        builder.Property(x => x.SessionPseudonym).HasColumnName("session_pseudonym").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ActorPseudonym).HasColumnName("actor_pseudonym").HasMaxLength(64);
        builder.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.LastActivityAtUtc).HasColumnName("last_activity_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.EndedAtUtc).HasColumnName("ended_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.DurationSeconds).HasColumnName("duration_seconds");
        builder.Property(x => x.PageViewCount).HasColumnName("page_view_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.EventCount).HasColumnName("event_count").HasDefaultValue(0).IsRequired();

        builder.HasIndex(x => x.StartedAtUtc)
            .IsDescending()
            .HasDatabaseName("ix_pa_sessions_started");

        builder.HasIndex(x => new { x.ActorPseudonym, x.StartedAtUtc })
            .IsDescending(false, true)
            .HasFilter("actor_pseudonym IS NOT NULL")
            .HasDatabaseName("ix_pa_sessions_actor");
    }
}
