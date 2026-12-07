using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class ProductAnalyticsOutboxMessageConfiguration : IEntityTypeConfiguration<ProductAnalyticsOutboxMessage>
{
    public void Configure(EntityTypeBuilder<ProductAnalyticsOutboxMessage> builder)
    {
        builder.ToTable("ProductAnalyticsOutboxMessages", table =>
        {
            table.HasCheckConstraint(
                "CK_ProductAnalyticsOutboxMessages_Status",
                "\"DeliveryStatus\" IN ('Pending', 'Published', 'Dead')");
            table.HasCheckConstraint(
                "CK_ProductAnalyticsOutboxMessages_Stream",
                "\"Stream\" IN ('product_analytics', 'task_workflows', 'system_performance', 'security_audit')");
            table.HasCheckConstraint(
                "CK_ProductAnalyticsOutboxMessages_AttemptCount",
                "\"AttemptCount\" >= 0");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.EventId).IsRequired();
        builder.Property(x => x.Stream).IsRequired().HasMaxLength(ProductAnalyticsOutboxMessage.MaxStreamLength);
        builder.Property(x => x.EventType).IsRequired().HasMaxLength(ProductAnalyticsOutboxMessage.MaxEventTypeLength);
        builder.Property(x => x.SchemaVersion).IsRequired().HasMaxLength(ProductAnalyticsOutboxMessage.MaxSchemaVersionLength);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(ProductAnalyticsOutboxMessage.MaxSourceLength);
        builder.Property(x => x.ActorPseudonym).HasMaxLength(ProductAnalyticsOutboxMessage.MaxPseudonymLength);
        builder.Property(x => x.SessionPseudonym).HasMaxLength(ProductAnalyticsOutboxMessage.MaxPseudonymLength);
        builder.Property(x => x.CorrelationId).HasMaxLength(ProductAnalyticsOutboxMessage.MaxCorrelationIdLength);
        builder.Property(x => x.ConsentPolicyVersion).HasMaxLength(ProductAnalyticsOutboxMessage.MaxPolicyVersionLength);
        builder.Property(x => x.PayloadJson).IsRequired();
        builder.Property(x => x.DeliveryStatus).IsRequired().HasMaxLength(ProductAnalyticsOutboxMessage.MaxStatusLength);
        builder.Property(x => x.LastError).HasMaxLength(ProductAnalyticsOutboxMessage.MaxErrorLength);

        builder.HasIndex(x => x.EventId)
            .IsUnique()
            .HasDatabaseName("UX_ProductAnalyticsOutboxMessages_EventId");

        builder.HasIndex(x => new { x.DeliveryStatus, x.NextAttemptAtUtc, x.LockedUntilUtc, x.Id })
            .HasDatabaseName("IX_ProductAnalyticsOutboxMessages_Dispatch");
    }
}
