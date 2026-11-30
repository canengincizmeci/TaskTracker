using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class TaskCollaborativeMlConsentEventConfiguration : IEntityTypeConfiguration<TaskCollaborativeMlConsentEvent>
{
    public void Configure(EntityTypeBuilder<TaskCollaborativeMlConsentEvent> builder)
    {
        builder.Property(x => x.PolicyVersion).HasMaxLength(TaskMlConsentEvent.MaxPolicyVersionLength);
        builder.HasOne(x => x.TaskRequest).WithMany().HasForeignKey(x => x.TaskRequestId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.TaskRequestId, x.ActorUserId, x.Id })
            .HasDatabaseName("IX_TaskCollaborativeMlConsentEvents_Task_Actor_Id");
    }
}
