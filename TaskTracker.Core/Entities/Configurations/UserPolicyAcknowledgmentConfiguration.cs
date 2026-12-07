using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class UserPolicyAcknowledgmentConfiguration : IEntityTypeConfiguration<UserPolicyAcknowledgment>
{
    public void Configure(EntityTypeBuilder<UserPolicyAcknowledgment> builder)
    {
        builder.ToTable("UserPolicyAcknowledgments", table =>
        {
            table.HasCheckConstraint(
                "CK_UserPolicyAcknowledgments_PolicyType",
                "\"PolicyType\" IN ('terms_of_service', 'privacy_notice', 'ml_data_usage')");
            table.HasCheckConstraint(
                "CK_UserPolicyAcknowledgments_Source",
                "\"Source\" IN ('registration', 'privacy_center')");
            table.HasCheckConstraint(
                "CK_UserPolicyAcknowledgments_PolicyVersion",
                "length(trim(\"PolicyVersion\")) > 0");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.PolicyType)
            .IsRequired()
            .HasMaxLength(UserPolicyAcknowledgment.MaxPolicyTypeLength);
        builder.Property(x => x.PolicyVersion)
            .IsRequired()
            .HasMaxLength(UserPolicyAcknowledgment.MaxPolicyVersionLength);
        builder.Property(x => x.Source)
            .IsRequired()
            .HasMaxLength(UserPolicyAcknowledgment.MaxSourceLength);
        builder.Property(x => x.AcknowledgedAtUtc).IsRequired();

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.UserId, x.PolicyType, x.PolicyVersion })
            .IsUnique()
            .HasDatabaseName("IX_UserPolicyAcknowledgments_User_PolicyType_Version");

        builder.HasIndex(x => new { x.UserId, x.AcknowledgedAtUtc, x.Id })
            .HasDatabaseName("IX_UserPolicyAcknowledgments_User_Acknowledged_Id");
    }
}
