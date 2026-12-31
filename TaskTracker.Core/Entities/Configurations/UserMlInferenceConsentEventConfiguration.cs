using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class UserMlInferenceConsentEventConfiguration : IEntityTypeConfiguration<UserMlInferenceConsentEvent>
{
    public void Configure(EntityTypeBuilder<UserMlInferenceConsentEvent> builder)
    {
        builder.ToTable("UserMlInferenceConsentEvents", table =>
        {
            table.HasCheckConstraint(
                "CK_UserMlInferenceConsentEvents_Scope",
                "\"Scope\" IN ('experimental_task_prediction')");
            table.HasCheckConstraint(
                "CK_UserMlInferenceConsentEvents_Source",
                "\"Source\" IN ('privacy_center', 'api')");
            table.HasCheckConstraint(
                "CK_UserMlInferenceConsentEvents_PolicyVersion",
                "length(trim(\"PolicyVersion\")) > 0");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Scope).IsRequired().HasMaxLength(UserMlInferenceConsentEvent.MaxScopeLength);
        builder.Property(x => x.PolicyVersion).IsRequired().HasMaxLength(UserMlInferenceConsentEvent.MaxPolicyVersionLength);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(UserMlInferenceConsentEvent.MaxSourceLength);
        builder.Property(x => x.OccurredAtUtc).IsRequired();

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.UserId, x.Scope, x.OccurredAtUtc, x.Id })
            .HasDatabaseName("IX_UserMlInferenceConsentEvents_User_Scope_Occurred_Id");
    }
}
