using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class PersonalDataExportAuditEventConfiguration : IEntityTypeConfiguration<PersonalDataExportAuditEvent>
{
    public void Configure(EntityTypeBuilder<PersonalDataExportAuditEvent> builder)
    {
        builder.ToTable("PersonalDataExportAuditEvents", table =>
        {
            table.HasCheckConstraint(
                "CK_PersonalDataExportAuditEvents_EventType",
                "\"EventType\" IN ('requested', 'processing_started', 'completed', 'failed', 'download_authorized', 'download_denied', 'expired', 'cancelled')");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.EventType).IsRequired().HasMaxLength(PersonalDataExportAuditEvent.MaxEventTypeLength);
        builder.Property(x => x.DetailCode).HasMaxLength(PersonalDataExportAuditEvent.MaxDetailCodeLength);
        builder.Property(x => x.OccurredAtUtc).IsRequired();

        builder.HasOne(x => x.ExportRequest)
            .WithMany()
            .HasForeignKey(x => x.ExportRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ExportRequestId, x.OccurredAtUtc, x.Id })
            .HasDatabaseName("IX_PersonalDataExportAuditEvents_Request_Occurred_Id");

        builder.HasIndex(x => new { x.ActorUserId, x.OccurredAtUtc, x.Id })
            .HasDatabaseName("IX_PersonalDataExportAuditEvents_Actor_Occurred_Id");
    }
}
