using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class SubTaskPlanningRevisionConfiguration : IEntityTypeConfiguration<SubTaskPlanningRevision>
{
    public void Configure(EntityTypeBuilder<SubTaskPlanningRevision> builder)
    {
        builder.ToTable("SubTaskPlanningRevisions", table => table.HasCheckConstraint(
            "CK_SubTaskPlanningRevisions_SubTaskVersion", "\"SubTaskVersion\" > 0"));
        builder.HasKey(x => new { x.SubTaskId, x.SubTaskVersion });
        builder.Property(x => x.ChangedAtUtc)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        SubTaskPlanningSnapshotConfiguration.ConfigurePlan(builder.ComplexProperty(x => x.Before));
        SubTaskPlanningSnapshotConfiguration.ConfigurePlan(builder.ComplexProperty(x => x.After));
        builder.HasIndex(x => new { x.SubTaskId, x.ChangedAtUtc, x.SubTaskVersion });
        builder.HasOne(x => x.SubTask).WithMany()
            .HasForeignKey(x => new { x.SubTaskId, x.TaskRequestId })
            .HasPrincipalKey(x => new { x.Id, x.TaskRequestId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ChangedByUser).WithMany().HasForeignKey(x => x.ChangedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
