using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class MlDatasetExportAuditConfiguration : IEntityTypeConfiguration<MlDatasetExportAudit>
{
    public void Configure(EntityTypeBuilder<MlDatasetExportAudit> builder)
    {
        builder.ToTable("MlDatasetExportAudits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ExportType).IsRequired().HasMaxLength(32);
        builder.Property(x => x.SchemaVersion).IsRequired().HasMaxLength(32);
        builder.Property(x => x.OwnerPolicyVersion).IsRequired().HasMaxLength(32);
        builder.Property(x => x.CollaborativePolicyVersion).IsRequired().HasMaxLength(32);
        builder.Property(x => x.ConsentEpochSha256).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ContentSha256).IsRequired().HasMaxLength(64);
        builder.Property(x => x.VerificationOutcome).IsRequired().HasMaxLength(32);
        builder.Property(x => x.CreatedAtUtc).IsRequired();

        builder.HasOne<User>().WithMany().HasForeignKey(x => x.InitiatingUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.InitiatingUserId, x.CreatedAtUtc, x.Id });
    }
}
