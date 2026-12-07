using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker.Data.Configurations;

public sealed class ProductAnalyticsSecurityAuditEventConfiguration : IEntityTypeConfiguration<ProductAnalyticsSecurityAuditEvent>
{
    public void Configure(EntityTypeBuilder<ProductAnalyticsSecurityAuditEvent> builder)
    {
        builder.ToTable("security_audit_events", "product_analytics", t =>
        {
            t.HasCheckConstraint("CK_pa_security_ml_eligible_false", "ml_eligible = FALSE");
        });

        builder.HasKey(x => x.EventId);

        builder.Property(x => x.EventId).HasColumnName("event_id").ValueGeneratedNever();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(64).IsRequired();
        builder.Property(x => x.SchemaVersion).HasColumnName("schema_version").HasMaxLength(16).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(x => x.ActorPseudonym).HasColumnName("actor_pseudonym").HasMaxLength(64);
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(x => x.MlEligible).HasColumnName("ml_eligible").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.RetentionCategory)
            .HasColumnName("retention_category")
            .HasMaxLength(32)
            .HasDefaultValue("security_audit")
            .IsRequired();
        builder.Property(x => x.PropertiesJson)
            .HasColumnName("properties")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb")
            .IsRequired();

        builder.HasOne(x => x.Receipt)
            .WithOne()
            .HasForeignKey<ProductAnalyticsSecurityAuditEvent>(x => x.EventId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.OccurredAtUtc, x.EventType })
            .IsDescending(true, false)
            .HasDatabaseName("ix_pa_security_occurred_type");
    }
}
