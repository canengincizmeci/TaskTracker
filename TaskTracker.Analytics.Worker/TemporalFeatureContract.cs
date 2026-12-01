namespace TaskTracker.Analytics.Worker;

public sealed record TemporalConsentScope(int TaskId, int? WorkspaceId);

public sealed record TemporalDeadlineFeatures(DateOnly? OriginalDueDate, DateTime? OriginalDueAtUtc,
    DateOnly? CurrentDueDateAtPrediction, DateTime? CurrentDueAtPredictionUtc,
    bool? HasOriginalDeadline, bool? HasDeadlineAtPrediction, int? DueRevisionCount, DateTime? LastDueRevisionAtUtc,
    decimal? DueExtensionSeconds, decimal? DeadlineSlackSeconds, bool? IsOverdueAtPrediction);

public sealed record TemporalWorkflowFeatures(decimal? CurrentEpisodeAgeSeconds, decimal? CurrentStageAgeSeconds,
    decimal? TotalElapsedWorkflowSeconds, int? CompletedEpisodeCount, int? ReopenCount,
    int? ReviewCycleCount, int? ReworkCycleCount, decimal? TimeInReviewSeconds, decimal? TimeInReworkSeconds,
    decimal? TimeInProgressSeconds, decimal? TimeAwaitingSubmissionSeconds, int? AssignmentChangeCount,
    bool? IsBlockedBySubtasks);

public sealed record TemporalFeatureQuality(IReadOnlyList<string> Flags, string OriginalDeadlineAvailability,
    string CurrentDeadlineAvailability, string WorkflowAvailability);

public sealed record TemporalEligibility(string PolicyVersion, bool Eligible, string Reason);

public sealed record TemporalFeatureRow(int FeatureSchemaVersion, string SubjectType, int SubjectKey,
    Guid KnowledgeCheckpointId, DateTime PredictionAtUtc, TemporalConsentScope ConsentScope, string ConsentEpoch,
    TemporalDeadlineFeatures Deadline, TemporalWorkflowFeatures Workflow, TemporalFeatureQuality FeatureQuality,
    TemporalEligibility ModelBEligibility, TemporalEligibility ModelCEligibility);

public sealed record TemporalFeatureSet(string Contract, int FeatureSchemaVersion, Guid KnowledgeCheckpointId,
    DateTime KnowledgeCutoffUtc, string EventSetSha256, DateTime PredictionAtUtc, IReadOnlyList<TemporalFeatureRow> Rows);
