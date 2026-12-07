namespace TaskTracker.Core.Entities.Concrete;

/// <summary>An immutable record of a user's opt-in or opt-out decision for optional product usage analytics.</summary>
public class UserProductAnalyticsConsentEvent : IEntity
{
    public const string ScopeProductUsage = "product_usage";
    public const string CurrentPolicyVersion = "product-analytics-1.0";
    public const string SourcePrivacyCenter = "privacy_center";
    public const string SourceApi = "api";

    public const int MaxScopeLength = 32;
    public const int MaxPolicyVersionLength = 32;
    public const int MaxSourceLength = 32;

    public int Id { get; init; }
    public int UserId { get; init; }
    public User User { get; init; } = null!;
    public required string Scope { get; init; }
    public bool Granted { get; init; }
    public required string PolicyVersion { get; init; }
    public required string Source { get; init; }
    public DateTime OccurredAtUtc { get; init; }
}
