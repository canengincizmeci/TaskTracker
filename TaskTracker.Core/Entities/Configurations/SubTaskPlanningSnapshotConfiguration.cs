using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class SubTaskPlanningSnapshotConfiguration : IEntityTypeConfiguration<SubTaskPlanningSnapshot>
{
    public void Configure(EntityTypeBuilder<SubTaskPlanningSnapshot> builder)
    {
        builder.ToTable("SubTaskPlanningSnapshots", table => table.HasCheckConstraint(
            "CK_SubTaskPlanningSnapshots_UtcOffsetMinutes", "\"InitialUtcOffsetMinutes\" BETWEEN -720 AND 840"));
        builder.HasKey(x => x.SubTaskId);
        builder.Property(x => x.CreatedAtUtc)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        ConfigurePlan(builder.ComplexProperty(x => x.InitialPlan));
        builder.HasOne(x => x.SubTask).WithMany()
            .HasForeignKey(x => new { x.SubTaskId, x.TaskRequestId })
            .HasPrincipalKey(x => new { x.Id, x.TaskRequestId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    internal static void ConfigurePlan(ComplexPropertyBuilder<SubTaskPlan> builder)
    {
        builder.IsRequired();
        builder.Property(x => x.Title).IsRequired().HasMaxLength(SubTask.MaxTitleLength);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(SubTask.MaxDescriptionLength);
        builder.Property(x => x.Priority).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.DueDate).HasColumnType("date");
    }
}
