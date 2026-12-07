namespace TaskTracker.Entities.DTOs;

public sealed record PersonalDataExportRequestDto(
    Guid Id,
    string Status,
    string SchemaVersion,
    DateTime RequestedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? ExpiresAtUtc,
    DateTime? CancelledAtUtc,
    int AttemptCount,
    string? FailureCode,
    long? ArchiveSizeBytes,
    string? ArchiveSha256,
    bool CanDownload,
    bool CanCancel);

public sealed record PersonalDataExportHistoryPageDto(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<PersonalDataExportRequestDto> Items);

public sealed class PersonalDataExportDownloadDto
{
    public required Stream Content { get; init; }
    public required string FileName { get; init; }
    public required string Sha256 { get; init; }
    public long SizeBytes { get; init; }
}

// --- Allow-listed DSAR Archive Payload DTOs (never serialize EF entities directly) ---

public sealed record DsarExportManifestDto(
    string SchemaVersion,
    Guid ExportRequestId,
    DateTime GeneratedAtUtc,
    int SubjectUserId,
    bool MlConsentRequired,
    IReadOnlyDictionary<string, int> RecordCounts,
    IReadOnlyList<DsarCategoryStatusDto> Categories,
    IReadOnlyDictionary<string, string> EntrySha256,
    IReadOnlyList<string> Limitations);

public sealed record DsarCategoryStatusDto(
    string Category,
    string FileName,
    string Disposition,
    string Note);

public sealed record DsarProfileDto(
    int UserId,
    string FirstName,
    string LastName,
    string UserName,
    string Email,
    string? PhoneNumber,
    bool IsEmailVerified,
    DateTime? EmailVerifiedAtUtc,
    bool IsPhoneVerified,
    DateTime? PhoneVerifiedAtUtc,
    bool AccountActive,
    IReadOnlyList<string> Roles);

public sealed record DsarPreferencesDto(
    string? PreferredLanguage);

public sealed record DsarPolicyAcknowledgmentDto(
    string PolicyType,
    string PolicyVersion,
    DateTime AcknowledgedAtUtc,
    string Source);

public sealed record DsarConsentHistoryBundleDto(
    IReadOnlyList<DsarTaskConsentEventDto> OwnedTaskMlConsents,
    IReadOnlyList<DsarCollaborativeConsentEventDto> CollaborativeMlConsents,
    IReadOnlyList<DsarParticipationConsentEventDto> SubTaskParticipationConsents,
    IReadOnlyList<DsarWorkingAccessEpochDto> WorkingAccessEpochs);

public sealed record DsarTaskConsentEventDto(
    int EventId,
    int TaskRequestId,
    bool Granted,
    string PolicyVersion,
    DateTime OccurredAtUtc);

public sealed record DsarCollaborativeConsentEventDto(
    int EventId,
    int TaskRequestId,
    bool Granted,
    string PolicyVersion,
    DateTime AccessStartedAtUtc,
    DateTime OccurredAtUtc);

public sealed record DsarParticipationConsentEventDto(
    int EventId,
    int TaskRequestId,
    int SubTaskId,
    int SubTaskAssignmentId,
    int? WorkingAccessEpochId,
    bool Granted,
    string EventType,
    string PolicyVersion,
    DateTime OccurredAtUtc);

public sealed record DsarWorkingAccessEpochDto(
    int EpochId,
    int TaskRequestId,
    int? WorkspaceId,
    int EpochSequence,
    DateTime AccessStartedAtUtc,
    DateTime? AccessEndedAtUtc,
    string TransitionType,
    string? SourceTransitionType);

public sealed record DsarTaskDto(
    int TaskId,
    string RelationshipToUser,
    string Title,
    string? Description,
    string? Category,
    string Priority,
    string Status,
    int? WorkspaceId,
    DateTime CreatedAtUtc,
    DateOnly? DueDate,
    bool Active,
    DateTime? DeletedAtUtc);

public sealed record DsarSubTaskBundleDto(
    IReadOnlyList<DsarSubTaskItemDto> SubTasks,
    IReadOnlyList<DsarSubTaskAssignmentDto> Assignments);

public sealed record DsarSubTaskItemDto(
    int SubTaskId,
    int TaskRequestId,
    string RelationshipToUser,
    string Title,
    string? Description,
    string Priority,
    string Status,
    DateTime CreatedAtUtc,
    DateOnly? DueDate,
    bool Active,
    DateTime? DeletedAtUtc);

public sealed record DsarSubTaskAssignmentDto(
    int AssignmentId,
    int SubTaskId,
    string Status,
    DateTime? AssignedAtUtc,
    DateTime? RemovedAtUtc,
    string? RemovalReason);

public sealed record DsarSubmissionDto(
    string Scope,
    int SubmissionId,
    int TaskRequestId,
    int? SubTaskId,
    int? AssignmentId,
    int RevisionNumber,
    string Content,
    DateTime SubmittedAtUtc);

public sealed record DsarReviewDto(
    string Scope,
    int ReviewId,
    int SubmissionId,
    string Decision,
    string? Feedback,
    DateTime ReviewedAtUtc);

public sealed record DsarDiscussionMessageDto(
    int MessageId,
    int TaskRequestId,
    string Content,
    int DeliveryFileCount,
    DateTime CreatedAtUtc);

public sealed record DsarWorkspaceMembershipDto(
    int MembershipId,
    int WorkspaceId,
    string WorkspaceName,
    string Role,
    bool IsActive,
    DateTime JoinedAtUtc,
    DateTime? RemovedAtUtc);

public sealed record DsarInvitationDto(
    string Scope,
    int InvitationId,
    int TargetId,
    string Direction,
    string Status,
    string? PersonalNote,
    DateTime CreatedAtUtc,
    DateTime? RespondedAtUtc,
    DateTime? ExpiresAtUtc);

public sealed record DsarNotificationDto(
    int NotificationId,
    string Kind,
    string Title,
    string Message,
    bool IsRead,
    DateTime CreatedAtUtc,
    DateTime? ReadAtUtc);

public sealed record DsarActivityDto(
    string Scope,
    int ActivityId,
    int TargetId,
    string ActivityType,
    DateTime CreatedAtUtc);

public sealed record DsarAttachmentMetadataDto(
    int AttachmentId,
    int TaskRequestId,
    string Kind,
    string OriginalFileName,
    string ContentType,
    long SizeBytes,
    string? ContentSha256,
    DateTime CreatedAtUtc,
    bool IsDeleted,
    DateTime? DeletedAtUtc);

public sealed record DsarAnalyticsDisclosureDto(
    string AnalyticsDatabaseIsolationNote,
    bool SeparateAnalyticsRecordsDirectlyQueried,
    IReadOnlyList<DsarMlExportAuditDisclosureDto> InitiatedMlExports);

public sealed record DsarMlExportAuditDisclosureDto(
    Guid AuditId,
    int? WorkspaceId,
    bool EligibleOnly,
    int TotalRowCount,
    int EligibleRowCount,
    DateTime CreatedAtUtc);
