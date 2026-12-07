using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker.Data.Configurations;

public sealed class ProductAnalyticsEventConfiguration : IEntityTypeConfiguration<ProductAnalyticsEvent>
{
    public void Configure(EntityTypeBuilder<ProductAnalyticsEvent> builder)
    {
        builder.ToTable("events", "product_analytics", t =>
        {
            t.HasCheckConstraint(
                "CK_pa_events_stream",
                "stream IN ('product_analytics', 'task_workflows', 'system_performance')");
        });

        builder.HasKey(x => x.EventId);

        builder.Property(x => x.EventId).HasColumnName("event_id").ValueGeneratedNever();
        builder.Property(x => x.Stream).HasColumnName("stream").HasMaxLength(32).IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(64).IsRequired();
        builder.Property(x => x.SchemaVersion).HasColumnName("schema_version").HasMaxLength(16).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(x => x.ActorPseudonym).HasColumnName("actor_pseudonym").HasMaxLength(64);
        builder.Property(x => x.SessionPseudonym).HasColumnName("session_pseudonym").HasMaxLength(64);
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(x => x.ConsentPolicyVersion).HasColumnName("consent_policy_version").HasMaxLength(32);
        builder.Property(x => x.MlEligible).HasColumnName("ml_eligible").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.RetentionCategory)
            .HasColumnName("retention_category")
            .HasMaxLength(32)
            .HasDefaultValue("product_events")
            .IsRequired();
        builder.Property(x => x.RetentionExpiresAtUtc).HasColumnName("retention_expires_at_utc").HasColumnType("timestamptz");
        builder.Property(x => x.PropertiesJson)
            .HasColumnName("properties")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb")
            .IsRequired();

        builder.HasOne(x => x.Receipt)
            .WithOne()
            .HasForeignKey<ProductAnalyticsEvent>(x => x.EventId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.OccurredAtUtc, x.EventType })
            .IsDescending(true, false)
            .HasDatabaseName("ix_pa_events_occurred_type");

        builder.HasIndex(x => new { x.Stream, x.OccurredAtUtc })
            .IsDescending(false, true)
            .HasDatabaseName("ix_pa_events_stream_occurred");

        builder.HasIndex(x => new { x.ActorPseudonym, x.OccurredAtUtc })
            .IsDescending(false, true)
            .HasFilter("actor_pseudonym IS NOT NULL")
            .HasDatabaseName("ix_pa_events_actor_occurred");

        builder.HasIndex(x => new { x.SessionPseudonym, x.OccurredAtUtc })
            .IsDescending(false, true)
            .HasFilter("session_pseudonym IS NOT NULL")
            .HasDatabaseName("ix_pa_events_session_occurred");

        builder.HasIndex(x => x.RetentionExpiresAtUtc)
            .HasFilter("retention_expires_at_utc IS NOT NULL")
            .HasDatabaseName("ix_pa_events_retention_expires");
    }
}
