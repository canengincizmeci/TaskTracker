namespace TaskTracker.Core.Entities.Concrete;

/// <summary>An immutable record of a user's acknowledgment of a specific policy version.</summary>
public class UserPolicyAcknowledgment : IEntity
{
    public const string PolicyTermsOfService = "terms_of_service";
    public const string PolicyPrivacyNotice = "privacy_notice";
    public const string PolicyMlDataUsage = "ml_data_usage";

    public const string CurrentTermsVersion = "terms-1.0";
    public const string CurrentPrivacyNoticeVersion = "privacy-1.0";
    public const string CurrentMlPolicyVersion = "ml-policy-1.0";

    public const string SourceRegistration = "registration";
    public const string SourcePrivacyCenter = "privacy_center";

    public const int MaxPolicyTypeLength = 32;
    public const int MaxPolicyVersionLength = 32;
    public const int MaxSourceLength = 32;

    public int Id { get; init; }
    public int UserId { get; init; }
    public User User { get; init; } = null!;
    public required string PolicyType { get; init; }
    public required string PolicyVersion { get; init; }
    public DateTime AcknowledgedAtUtc { get; init; }
    public required string Source { get; init; }
}
