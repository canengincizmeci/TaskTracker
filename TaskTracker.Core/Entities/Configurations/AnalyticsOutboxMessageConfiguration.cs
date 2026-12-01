using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public sealed class AnalyticsOutboxMessageConfiguration : IEntityTypeConfiguration<AnalyticsOutboxMessage>
{
    public void Configure(EntityTypeBuilder<AnalyticsOutboxMessage> builder)
    {
        builder.ToTable("AnalyticsOutboxMessages", table =>
        {
            table.HasCheckConstraint("CK_AnalyticsOutboxMessages_SchemaVersion", "\"SchemaVersion\" > 0");
            table.HasCheckConstraint("CK_AnalyticsOutboxMessages_AggregateId", "\"AggregateId\" > 0");
            table.HasCheckConstraint("CK_AnalyticsOutboxMessages_ProcessingStatus",
                "\"ProcessingStatus\" IN ('pending', 'processing', 'awaiting_consent', 'delivered', 'suppressed', 'failed') AND \"AttemptCount\" >= 0");
            table.HasCheckConstraint("CK_AnalyticsOutboxMessages_Lease",
                "(\"ProcessingStatus\" = 'processing' AND \"LeaseOwner\" IS NOT NULL AND \"LeaseToken\" IS NOT NULL AND \"LeaseExpiresAtUtc\" IS NOT NULL) OR " +
                "(\"ProcessingStatus\" <> 'processing' AND \"LeaseOwner\" IS NULL AND \"LeaseToken\" IS NULL AND \"LeaseExpiresAtUtc\" IS NULL)");
        });
        builder.HasKey(x => x.SequenceNo);
        builder.Property(x => x.SequenceNo).ValueGeneratedOnAdd();
        builder.Property(x => x.EventType).HasMaxLength(96);
        builder.Property(x => x.AggregateType).HasMaxLength(32);
        builder.Property(x => x.SourceType).HasMaxLength(48);
        builder.Property(x => x.SourceKey).HasMaxLength(48);
        builder.Property(x => x.Payload).HasColumnType("jsonb");
        builder.Property(x => x.ProcessingStatus).HasMaxLength(16).HasDefaultValue("pending");
        builder.Property(x => x.AttemptCount).HasDefaultValue(0);
        builder.Property(x => x.NextAttemptAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
        builder.Property(x => x.LastErrorCode).HasMaxLength(64);
        builder.HasIndex(x => x.EventId).IsUnique();
        builder.HasIndex(x => new { x.SourceType, x.SourceKey, x.EventType }).IsUnique()
            .HasDatabaseName("IX_AnalyticsOutboxMessages_Source_EventType");
        builder.HasIndex(x => new { x.IsPriority, x.SequenceNo }).IsDescending(true, false);
        builder.HasIndex(x => new { x.AggregateType, x.AggregateId, x.SequenceNo })
            .HasDatabaseName("IX_AnalyticsOutboxMessages_Aggregate_SequenceNo");
        builder.HasIndex(x => new { x.NextAttemptAtUtc, x.SequenceNo })
            .HasFilter("\"ProcessingStatus\" = 'pending'").HasDatabaseName("IX_AnalyticsOutboxMessages_Pending");
        builder.HasIndex(x => new { x.NextAttemptAtUtc, x.SequenceNo }, "IX_AnalyticsOutboxMessages_AwaitingConsent")
            .HasFilter("\"ProcessingStatus\" = 'awaiting_consent'");
        builder.HasIndex(x => new { x.LeaseExpiresAtUtc, x.SequenceNo })
            .HasFilter("\"ProcessingStatus\" = 'processing'").HasDatabaseName("IX_AnalyticsOutboxMessages_Processing");
        builder.HasIndex(x => x.SequenceNo)
            .HasFilter("\"ProcessingStatus\" = 'failed'").HasDatabaseName("IX_AnalyticsOutboxMessages_Failed");
        builder.HasIndex(x => new { x.ProcessedAtUtc, x.SequenceNo })
            .HasFilter(AnalyticsOutboxMessage.RetentionCandidatePredicate)
            .HasDatabaseName("IX_AnalyticsOutboxMessages_Retention");
        builder.HasIndex(x => new { x.ProcessingStatus, x.OccurredAtUtc })
            .IncludeProperties(x => x.EventType)
            .HasFilter("\"ProcessingStatus\" IN ('pending', 'processing', 'awaiting_consent', 'failed')")
            .HasDatabaseName("IX_AnalyticsOutboxMessages_Backlog");
    }
}
