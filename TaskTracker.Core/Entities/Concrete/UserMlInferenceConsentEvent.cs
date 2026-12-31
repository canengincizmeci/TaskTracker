namespace TaskTracker.Core.Entities.Concrete;

/// <summary>
/// An immutable, append-only record of a user's opt-in or opt-out decision for experimental ML task prediction (inference).
/// Kept strictly separate from optional ML training dataset consent.
/// </summary>
public class UserMlInferenceConsentEvent : IEntity
{
    public const string ScopeExperimentalPrediction = "experimental_task_prediction";
    public const string CurrentPolicyVersion = "ml-inference-1.0";
    public const string SourcePrivacyCenter = "privacy_center";
    public const string SourceApi = "api";

    public const int MaxScopeLength = 64;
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
