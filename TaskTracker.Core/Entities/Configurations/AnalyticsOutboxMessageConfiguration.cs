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
        });
        builder.HasKey(x => x.SequenceNo);
        builder.Property(x => x.SequenceNo).ValueGeneratedOnAdd();
        builder.Property(x => x.EventType).HasMaxLength(96);
        builder.Property(x => x.AggregateType).HasMaxLength(32);
        builder.Property(x => x.SourceType).HasMaxLength(48);
        builder.Property(x => x.SourceKey).HasMaxLength(48);
        builder.Property(x => x.Payload).HasColumnType("jsonb");
        builder.HasIndex(x => x.EventId).IsUnique();
        builder.HasIndex(x => new { x.SourceType, x.SourceKey, x.EventType }).IsUnique()
            .HasDatabaseName("IX_AnalyticsOutboxMessages_Source_EventType");
        builder.HasIndex(x => new { x.IsPriority, x.SequenceNo }).IsDescending(true, false);
    }
}
