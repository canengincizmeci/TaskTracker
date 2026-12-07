using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

internal sealed class BusinessOutboxMessageConfiguration : IEntityTypeConfiguration<BusinessOutboxMessage>
{
    public void Configure(EntityTypeBuilder<BusinessOutboxMessage> builder)
    {
        builder.ToTable("BusinessOutboxMessages");
        builder.HasIndex(x => x.EventId).IsUnique();
        builder.HasIndex(x => x.InvitationId).IsUnique();
        builder.HasIndex(x => new { x.NextAttemptAtUtc, x.Id }).HasFilter("\"PublishedAtUtc\" IS NULL");
        builder.Property(x => x.EventType).HasMaxLength(96);
        builder.Property(x => x.LastErrorCode).HasMaxLength(48);
        builder.Property(x => x.DeliveryStatus).HasConversion<string>().HasMaxLength(16);
        builder.HasOne(x => x.Invitation).WithMany().HasForeignKey(x => x.InvitationId).OnDelete(DeleteBehavior.Cascade);
    }
}
