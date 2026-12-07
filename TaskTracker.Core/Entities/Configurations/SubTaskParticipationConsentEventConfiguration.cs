using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class SubTaskParticipationConsentEventConfiguration : IEntityTypeConfiguration<SubTaskParticipationConsentEvent>
{
    public void Configure(EntityTypeBuilder<SubTaskParticipationConsentEvent> builder)
    {
        builder.ToTable("SubTaskParticipationConsentEvents", table =>
        {
            table.HasCheckConstraint("CK_SubTaskParticipationConsentEvents_EventType",
                "(\"Granted\" = TRUE AND \"EventType\" = 'granted') OR (\"Granted\" = FALSE AND \"EventType\" = 'revoked')");
            table.HasCheckConstraint("CK_SubTaskParticipationConsentEvents_PolicyVersion",
                "length(trim(\"PolicyVersion\")) > 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.EventType).IsRequired().HasMaxLength(SubTaskParticipationConsentEvent.MaxEventTypeLength);
        builder.Property(x => x.PolicyVersion).IsRequired().HasMaxLength(SubTaskParticipationConsentEvent.MaxPolicyVersionLength);

        builder.HasOne(x => x.TaskRequest).WithMany().HasForeignKey(x => x.TaskRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.SubTask).WithMany().HasForeignKey(x => x.SubTaskId).OnDelete(DeleteBehavior.Restrict);
        // Composite FK binds consent to the exact assignment period, subtask, and actor user.
        builder.HasOne(x => x.SubTaskAssignment).WithMany()
            .HasForeignKey(x => new { x.SubTaskAssignmentId, x.SubTaskId, x.ActorUserId })
            .HasPrincipalKey(x => new { x.Id, x.SubTaskId, x.UserId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.WorkingAccessEpoch).WithMany().HasForeignKey(x => x.WorkingAccessEpochId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.SubTaskAssignmentId, x.ActorUserId, x.Id })
            .HasDatabaseName("IX_SubTaskParticipationConsentEvents_Assignment_Actor_Id");
        builder.HasIndex(x => new { x.TaskRequestId, x.ActorUserId, x.OccurredAtUtc, x.Id })
            .HasDatabaseName("IX_SubTaskParticipationConsentEvents_Task_Actor_Occurred_Id");
    }
}
