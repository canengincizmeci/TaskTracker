namespace TaskTracker.Analytics.Worker;

public sealed record ProcessSubject(string SubjectType, int SubjectKey, int? ParentTaskKey,
    bool? BlockedByOpenSubtasks, IReadOnlyList<string> HistoryQuality);

public sealed record ProcessEpisode(Guid EpisodeId, string SubjectType, int SubjectKey, DateTime StartedAtUtc,
    DateTime? EndedAtUtc, string StartReason, string? EndReason, string? CompletionKind, bool? IsOpen,
    IReadOnlyList<string> HistoryQuality, Guid KnowledgeCheckpointId);

public sealed record ProcessStage(Guid StageInstanceId, Guid EpisodeId, string StageType,
    DateTime EnteredAtUtc, DateTime? ExitedAtUtc, decimal? ElapsedSeconds, string? ExitKind,
    int AssignmentEpoch, int? SubmissionRevision, bool? IsActive, IReadOnlyList<string> HistoryQuality);

public sealed record ProcessAssignment(string SubjectType, int SubjectKey, int AssignmentEpoch,
    DateTime StartedAtUtc, DateTime? EndedAtUtc, string Responsibility, string Reason, bool ResponsibilityReset,
    IReadOnlyList<string> HistoryQuality);

public sealed record ProcessSubmission(Guid EpisodeId, int AssignmentEpoch, string SubmissionKey,
    int? SubmissionRevision, DateTime SubmittedAtUtc, string? ReviewKey, DateTime? ReviewedAtUtc, string? Decision);

public sealed record ProcessProjection(string Projection, int ProjectionSchemaVersion, DateTime PredictionAtUtc,
    Guid KnowledgeCheckpointId, string EventSetSha256, IReadOnlyList<string> HistoryQuality,
    IReadOnlyList<ProcessSubject> Subjects, IReadOnlyList<ProcessEpisode> Episodes, IReadOnlyList<ProcessStage> Stages,
    IReadOnlyList<ProcessAssignment> Assignments, IReadOnlyList<ProcessSubmission> Submissions);
