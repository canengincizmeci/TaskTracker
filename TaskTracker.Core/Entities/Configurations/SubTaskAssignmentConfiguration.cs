using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public sealed class SubTaskAssignmentConfiguration : IEntityTypeConfiguration<SubTaskAssignment>
{
    public void Configure(EntityTypeBuilder<SubTaskAssignment> builder)
    {
        builder.ToTable("SubTaskAssignments", table =>
        {
            table.HasCheckConstraint("CK_SubTaskAssignments_Status",
                "\"Status\" IN ('Pending','InProgress','InReview','Completed')");
            table.HasCheckConstraint("CK_SubTaskAssignments_Removal",
                "(\"RemovedAtUtc\" IS NULL AND \"RemovedByUserId\" IS NULL AND \"RemovalReason\" IS NULL) OR " +
                "(\"RemovedAtUtc\" IS NOT NULL AND (\"AssignedAtUtc\" IS NULL OR \"RemovedAtUtc\" >= \"AssignedAtUtc\") " +
                "AND \"RemovedByUserId\" IS NOT NULL AND \"RemovalReason\" IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.SubTaskId, x.UserId });
        builder.HasIndex(x => new { x.SubTaskId, x.UserId }).IsUnique().HasFilter("\"RemovedAtUtc\" IS NULL");
        builder.HasIndex(x => new { x.UserId, x.SubTaskId }).HasFilter("\"RemovedAtUtc\" IS NULL");
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.RemovalReason).HasMaxLength(1000);
        builder.HasOne(x => x.SubTask).WithMany(x => x.Assignments).HasForeignKey(x => x.SubTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.RemovedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
