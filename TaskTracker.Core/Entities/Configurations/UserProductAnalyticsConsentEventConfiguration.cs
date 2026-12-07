using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Core.Entities.Configurations;

public class UserProductAnalyticsConsentEventConfiguration : IEntityTypeConfiguration<UserProductAnalyticsConsentEvent>
{
    public void Configure(EntityTypeBuilder<UserProductAnalyticsConsentEvent> builder)
    {
        builder.ToTable("UserProductAnalyticsConsentEvents", table =>
        {
            table.HasCheckConstraint(
                "CK_UserProductAnalyticsConsentEvents_Scope",
                "\"Scope\" IN ('product_usage')");
            table.HasCheckConstraint(
                "CK_UserProductAnalyticsConsentEvents_Source",
                "\"Source\" IN ('privacy_center', 'api')");
            table.HasCheckConstraint(
                "CK_UserProductAnalyticsConsentEvents_PolicyVersion",
                "length(trim(\"PolicyVersion\")) > 0");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Scope).IsRequired().HasMaxLength(UserProductAnalyticsConsentEvent.MaxScopeLength);
        builder.Property(x => x.PolicyVersion).IsRequired().HasMaxLength(UserProductAnalyticsConsentEvent.MaxPolicyVersionLength);
        builder.Property(x => x.Source).IsRequired().HasMaxLength(UserProductAnalyticsConsentEvent.MaxSourceLength);
        builder.Property(x => x.OccurredAtUtc).IsRequired();

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.UserId, x.Scope, x.OccurredAtUtc, x.Id })
            .HasDatabaseName("IX_UserProductAnalyticsConsentEvents_User_Scope_Occurred_Id");
    }
}
