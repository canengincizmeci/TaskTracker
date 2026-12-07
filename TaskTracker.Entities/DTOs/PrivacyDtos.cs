namespace TaskTracker.Entities.DTOs;

public sealed record PrivacyOverviewDto(
    string CurrentPrivacyPolicyVersion,
    string CurrentTermsVersion,
    string CurrentMlPolicyVersion,
    DateTime? LastPolicyAcknowledgmentAtUtc,
    bool RequiresPolicyAcknowledgment,
    IReadOnlyList<string> PendingPolicies,
    PrivacyMlConsentSummaryDto MlConsentSummary,
    PrivacyConsentHistoryItemDto? MostRecentActivity);

public sealed record PrivacyMlConsentSummaryDto(
    int ActiveOwnedTaskConsentsCount,
    int ActiveCollaborativeConsentsCount,
    int ActiveParticipationPeriodConsentsCount,
    int AwaitingParticipationConsentsCount,
    int WithdrawnConsentsCount,
    bool HasAnyActiveMlConsent);

public sealed record PrivacyConsentOverviewDto(
    IReadOnlyList<PrivacyTaskConsentItemDto> OwnedTasks,
    IReadOnlyList<PrivacyCollaborativeConsentItemDto> CollaborativeTasks,
    IReadOnlyList<PrivacyParticipationConsentItemDto> ParticipationPeriods);

public sealed record PrivacyTaskConsentItemDto(
    int TaskId,
    string TaskTitle,
    long TaskVersion,
    string CurrentStatus,
    string? PolicyVersion,
    string CurrentPolicyVersion,
    DateTime? LastChangedAtUtc,
    bool CanGrant,
    bool CanWithdraw,
    bool IsHistorical);

public sealed record PrivacyCollaborativeConsentItemDto(
    int TaskId,
    string TaskTitle,
    long TaskVersion,
    string AccessLevel,
    string CurrentStatus,
    string? PolicyVersion,
    string CurrentPolicyVersion,
    DateTime AccessStartedAtUtc,
    DateTime? LastChangedAtUtc,
    bool CanGrant,
    bool CanWithdraw,
    bool IsHistorical);

public sealed record PrivacyParticipationConsentItemDto(
    int TaskId,
    string TaskTitle,
    int SubTaskId,
    string SubTaskTitle,
    long SubTaskVersion,
    int SubTaskAssignmentId,
    string Status,
    DateTime? AssignedAtUtc,
    DateTime? RemovedAtUtc,
    string? PolicyVersion,
    string CurrentPolicyVersion,
    DateTime? LastChangedAtUtc,
    bool CanGrant,
    bool CanWithdraw,
    bool EligibleForMlCollection);

public sealed record PrivacyConsentHistoryPageDto(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<PrivacyConsentHistoryItemDto> Items);

public sealed record PrivacyConsentHistoryItemDto(
    string EventId,
    string EventType,
    string Scope,
    string Status,
    string? PolicyVersion,
    DateTime OccurredAtUtc,
    int? TaskId,
    string? TaskTitle,
    int? SubTaskId,
    string? SubTaskTitle,
    int? SubTaskAssignmentId,
    string Details);

public sealed record PrivacyPolicySectionDto(
    string Heading,
    string Body);

public sealed record PolicyAcknowledgmentRecordDto(
    string PolicyType,
    string PolicyVersion,
    DateTime AcknowledgedAtUtc,
    string Source);

public sealed record PrivacyPolicyDocumentDto(
    string PolicyType,
    string Version,
    DateTime PublishedAtUtc,
    bool RequiresLegalReview,
    string LegalReviewNotice,
    string Title,
    string Summary,
    IReadOnlyList<PrivacyPolicySectionDto> Sections,
    bool AcknowledgedCurrentVersion,
    DateTime? CurrentVersionAcknowledgedAtUtc,
    IReadOnlyList<PolicyAcknowledgmentRecordDto> AcknowledgmentHistory);

public sealed record PrivacyDataProcessingCategoryDto(
    string CategoryKey,
    string Title,
    string Description,
    string Purpose,
    bool Optional,
    string RetentionDisclosure,
    string WithdrawalGuidance);

public sealed class AcknowledgePolicyDto
{
    public string PolicyType { get; set; } = string.Empty;
    public string PolicyVersion { get; set; } = string.Empty;
}

public sealed record PolicyAcknowledgmentResultDto(
    string PolicyType,
    string PolicyVersion,
    DateTime AcknowledgedAtUtc,
    string Source,
    bool AlreadyAcknowledged);
