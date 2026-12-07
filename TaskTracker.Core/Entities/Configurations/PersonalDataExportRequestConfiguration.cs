using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class PersonalDataExportRequestConfiguration : IEntityTypeConfiguration<PersonalDataExportRequest>
{
    public void Configure(EntityTypeBuilder<PersonalDataExportRequest> builder)
    {
        builder.ToTable("PersonalDataExportRequests", table =>
        {
            table.HasCheckConstraint(
                "CK_PersonalDataExportRequests_Status",
                "\"Status\" IN ('Pending', 'Processing', 'Ready', 'Failed', 'Expired', 'Cancelled')");
            table.HasCheckConstraint(
                "CK_PersonalDataExportRequests_AttemptCount",
                "\"AttemptCount\" >= 0");
            table.HasCheckConstraint(
                "CK_PersonalDataExportRequests_SchemaVersion",
                "length(trim(\"SchemaVersion\")) > 0");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).IsRequired().HasMaxLength(PersonalDataExportRequest.MaxStatusLength);
        builder.Property(x => x.SchemaVersion).IsRequired().HasMaxLength(PersonalDataExportRequest.MaxSchemaVersionLength);
        builder.Property(x => x.RequestedAtUtc).IsRequired();
        builder.Property(x => x.LeaseOwner).HasMaxLength(PersonalDataExportRequest.MaxLeaseOwnerLength);
        builder.Property(x => x.FailureCode).HasMaxLength(PersonalDataExportRequest.MaxFailureCodeLength);
        builder.Property(x => x.StorageKey).HasMaxLength(PersonalDataExportRequest.MaxStorageKeyLength);
        builder.Property(x => x.ArchiveSha256).HasMaxLength(PersonalDataExportRequest.MaxSha256Length);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.UserId, x.RequestedAtUtc, x.Id })
            .HasDatabaseName("IX_PersonalDataExportRequests_User_Requested_Id");

        builder.HasIndex(x => new { x.Status, x.NextAttemptAtUtc, x.LeaseExpiresAtUtc })
            .HasDatabaseName("IX_PersonalDataExportRequests_Status_Next_Lease");

        builder.HasIndex(x => x.UserId)
            .IsUnique()
            .HasFilter("\"Status\" IN ('Pending', 'Processing')")
            .HasDatabaseName("UX_PersonalDataExportRequests_ActiveUser");
    }
}
