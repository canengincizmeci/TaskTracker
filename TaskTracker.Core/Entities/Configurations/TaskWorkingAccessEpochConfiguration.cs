using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class TaskWorkingAccessEpochConfiguration : IEntityTypeConfiguration<TaskWorkingAccessEpoch>
{
    public void Configure(EntityTypeBuilder<TaskWorkingAccessEpoch> builder)
    {
        builder.ToTable("TaskWorkingAccessEpochs", table =>
        {
            table.HasCheckConstraint("CK_TaskWorkingAccessEpochs_Sequence", "\"EpochSequence\" > 0");
            table.HasCheckConstraint("CK_TaskWorkingAccessEpochs_Interval",
                "\"AccessEndedAtUtc\" IS NULL OR \"AccessEndedAtUtc\" >= \"AccessStartedAtUtc\"");
            table.HasCheckConstraint("CK_TaskWorkingAccessEpochs_SourceTransitionId",
                "\"SourceTransitionId\" IS NULL OR \"SourceTransitionId\" > 0");
            table.HasCheckConstraint("CK_TaskWorkingAccessEpochs_TransitionType",
                "\"TransitionType\" IN ('task_created','invitation_accepted','workspace_joined'," +
                "'permission_upgraded','permission_downgraded','participant_removed','workspace_member_removed')");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.TransitionType).IsRequired().HasMaxLength(TaskWorkingAccessEpoch.MaxTransitionTypeLength);
        builder.Property(x => x.SourceTransitionType).HasMaxLength(TaskWorkingAccessEpoch.MaxSourceTransitionTypeLength);

        builder.HasOne(x => x.TaskRequest).WithMany().HasForeignKey(x => x.TaskRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.TaskRequestId, x.UserId, x.EpochSequence })
            .IsUnique()
            .HasDatabaseName("IX_TaskWorkingAccessEpochs_Task_User_Sequence");
        builder.HasIndex(x => new { x.TaskRequestId, x.UserId, x.AccessStartedAtUtc, x.Id })
            .HasDatabaseName("IX_TaskWorkingAccessEpochs_Task_User_Started_Id");
    }
}
