namespace TaskTracker.Entities.DTOs;

public sealed class ProductAnalyticsEventInputDto
{
    public Guid EventId { get; set; }
    public string Stream { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string SchemaVersion { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string? CorrelationId { get; set; }
    public Dictionary<string, string?> Properties { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ProductAnalyticsIngestBatchDto
{
    public List<ProductAnalyticsEventInputDto> Events { get; set; } = [];
}

public sealed record ProductAnalyticsIngestResultDto(
    int AcceptedCount,
    int RejectedNoConsentCount,
    int DuplicateCount);

public sealed record ProductAnalyticsConsentDto(
    string Scope,
    bool Granted,
    string CurrentPolicyVersion,
    string? PolicyVersion,
    DateTime? LastChangedAtUtc);

public sealed class UpdateProductAnalyticsConsentDto
{
    public bool Granted { get; set; }
    public string PolicyVersion { get; set; } = string.Empty;
}

public sealed record ProductAnalyticsAdminSummaryDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool ProductAnalyticsStoreConfigured,
    int DailyActiveUsers,
    int WeeklyActiveUsers,
    int MonthlyActiveUsers,
    int NewRegistrations,
    int ReturningUsers,
    int SessionCount,
    double AverageSessionDurationSeconds,
    int PageViewCount,
    IReadOnlyList<ProductAnalyticsCountItemDto> TopPages,
    IReadOnlyList<ProductAnalyticsCountItemDto> FeatureAdoption,
    int TasksCreated,
    int TasksCompleted,
    double? TaskCompletionRatio,
    int SubTasksCreated,
    int SubTasksApproved,
    double? SubTaskCompletionRate,
    int InvitationsSent,
    int InvitationsAccepted,
    int CollaborationActivityCount,
    int SearchCount,
    int SearchNoResultsCount,
    int ApiRequestCount,
    int ApiErrorCount,
    double? ApiErrorRate,
    int ValidationFailureCount,
    int ClientErrorCount,
    double ApiLatencyP50Ms,
    double ApiLatencyP95Ms,
    double ApiLatencyP99Ms,
    int WorkerRetryCount,
    int WorkerFailureCount);

public sealed record ProductAnalyticsCountItemDto(
    string Key,
    int Count);

public sealed record AnalyticsTimeSeriesPointDto(
    string Date,
    int Count,
    double? Value = null);

public sealed record AdminEngagementAnalyticsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    string ActiveUserDefinition,
    int PlatformNewRegistrations,
    int ConsentedActiveUsers,
    int DailyActiveUsers,
    int WeeklyActiveUsers,
    int MonthlyActiveUsers,
    int ReturningUsers,
    double? DauMauRatio,
    int TotalSessions,
    double? SessionsPerActiveUser,
    double AverageSessionDurationSeconds,
    double MedianSessionDurationSeconds,
    int ExplicitEndedSessions,
    int ObservedActivityOnlySessions,
    int InactivityEstimatedSessions,
    int PageViews,
    double? PagesPerSession,
    IReadOnlyList<ProductAnalyticsCountItemDto> TopPages,
    IReadOnlyList<AnalyticsTimeSeriesPointDto> ActiveUserTrend);

public sealed record FeatureUsageRowDto(
    string Feature,
    int UsageCount,
    int UniqueUsers,
    double? AdoptionRate,
    int FirstTimeUsers,
    int RepeatUsers);

public sealed record AdminFeatureAdoptionDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    int ConsentedActiveUsers,
    IReadOnlyList<FeatureUsageRowDto> Features,
    IReadOnlyList<AnalyticsTimeSeriesPointDto> FeatureTrend,
    int SearchCount,
    int SearchResultsReturnedCount,
    int SearchNoResultsCount,
    double? SearchResultRate,
    double? SearchNoResultRate);

public sealed record WorkflowTimingMetricDto(
    string Name,
    bool Available,
    double? MedianSeconds,
    int SampleSize,
    string? UnavailableReason);

public sealed record AdminWorkflowAnalyticsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    int TasksCreated,
    int TasksCompleted,
    int TasksReopened,
    int TasksArchived,
    int SubTasksCreated,
    int SubTasksAssigned,
    int SubTasksReassigned,
    int SubTasksSubmitted,
    int SubTasksApproved,
    int SubTaskRevisionRequests,
    int InvitationsSent,
    int InvitationsAccepted,
    int InvitationsRejected,
    int WorkspacesCreated,
    int WorkspacesJoined,
    int WorkspacesLeft,
    int CollaborationFrequency,
    double? TaskActivityRatio,
    double? TaskCohortCompletionRate,
    int TaskCohortSampleSize,
    double? RevisionFrequencyPerSubmission,
    WorkflowTimingMetricDto TimeToTaskCompletion,
    WorkflowTimingMetricDto TimeToFirstSubmission,
    WorkflowTimingMetricDto TimeToApproval);

public sealed record FunnelStepDto(
    string StepKey,
    string EventType,
    int UniqueUsers,
    double? ConversionFromPrevious,
    double? ConversionFromStart);

public sealed record AnalyticsFunnelDto(
    string FunnelKey,
    string PopulationLabel,
    int WindowDays,
    bool Available,
    string? UnavailableReason,
    IReadOnlyList<FunnelStepDto> Steps);

public sealed record AdminFunnelsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    int WindowDays,
    IReadOnlyList<AnalyticsFunnelDto> Funnels);

public sealed record RetentionCohortRowDto(
    string CohortDate,
    int CohortSize,
    double? Day1Retention,
    double? Day7Retention,
    double? Day30Retention,
    double? Week1Retention,
    double? Week2Retention,
    bool Day1Mature,
    bool Day7Mature,
    bool Day30Mature);

public sealed record AdminRetentionDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    string PopulationLabel,
    int ReturningActiveUsers,
    IReadOnlyList<RetentionCohortRowDto> Cohorts);

public sealed record EndpointLatencyRowDto(
    string EndpointCategory,
    int RequestCount,
    int ErrorCount,
    double P50Ms,
    double P95Ms,
    double P99Ms);

public sealed record PagePerfBreakdownDto(
    string NavigationSource,
    int SampleCount,
    double MedianMs,
    double P95Ms,
    double? MedianTtfbMs);

public sealed record AdminSystemPerformanceDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    int RequestVolume,
    int SuccessfulRequests,
    int FailedRequests,
    int Http4xxCount,
    int Http5xxCount,
    double? Http4xxRate,
    double? Http5xxRate,
    double ApiLatencyP50Ms,
    double ApiLatencyP95Ms,
    double ApiLatencyP99Ms,
    IReadOnlyList<EndpointLatencyRowDto> EndpointLatencies,
    int FrontendErrorCount,
    int ClientErrorCount,
    IReadOnlyList<PagePerfBreakdownDto> PagePerformance,
    int WorkerRetryCount,
    int WorkerFailureCount,
    int DependencyFailureCount);

public sealed record SecurityAuditItemDto(
    Guid EventId,
    string EventType,
    DateTime OccurredAtUtc,
    string Source,
    string? Outcome);

public sealed record AdminSecurityAuditDto(
    DateTime FromUtc,
    DateTime ToUtc,
    bool Configured,
    int LoginSucceededCount,
    int LoginFailedCount,
    int ConsentUpdatedCount,
    int DsarRequestedCount,
    int DsarDownloadedCount,
    int TotalItems,
    int Page,
    int PageSize,
    IReadOnlyList<SecurityAuditItemDto> Items);

public sealed record AdminPipelineHealthDto(
    bool OperationalDbConnected,
    bool ProductAnalyticsDbConnected,
    int PendingOutboxCount,
    int PublishedOutboxCount,
    int FailedOutboxCount,
    int SuppressedOutboxCount,
    double? OldestPendingAgeSeconds,
    int TotalEventReceipts,
    DateTime? LastIngestedAtUtc,
    int Last24hIngestedCount,
    bool WorkerHealthyHint,
    int? DuplicateEventCount,
    int? DeadLetterQueueCount,
    string? UnavailableMetricsNote);
