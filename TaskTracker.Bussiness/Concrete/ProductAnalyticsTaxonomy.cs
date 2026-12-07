using System.Security.Cryptography;
using System.Text;

namespace TaskTracker.Bussiness.Concrete;

public static class ProductAnalyticsTaxonomy
{
    public const string CurrentSchemaVersion = "pa-1.0";

    public const string StreamProductAnalytics = "product_analytics";
    public const string StreamTaskWorkflows = "task_workflows";
    public const string StreamSystemPerformance = "system_performance";
    public const string StreamSecurityAudit = "security_audit";

    public static readonly IReadOnlySet<string> AllowedStreams = new HashSet<string>(StringComparer.Ordinal)
    {
        StreamProductAnalytics,
        StreamTaskWorkflows,
        StreamSystemPerformance,
        StreamSecurityAudit
    };

    public static readonly IReadOnlySet<string> FrontendIngestibleStreams = new HashSet<string>(StringComparer.Ordinal)
    {
        StreamProductAnalytics
    };

    public static readonly IReadOnlyDictionary<string, string> EventStreamMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Product analytics
            ["page_view"] = StreamProductAnalytics,
            ["page_exit"] = StreamProductAnalytics,
            ["route_transition"] = StreamProductAnalytics,
            ["navigation_source"] = StreamProductAnalytics,
            ["session_started"] = StreamProductAnalytics,
            ["session_ended"] = StreamProductAnalytics,
            ["session_duration"] = StreamProductAnalytics,
            ["feature_opened"] = StreamProductAnalytics,
            ["feature_used"] = StreamProductAnalytics,
            ["feature_abandoned"] = StreamProductAnalytics,
            ["navigation_completed"] = StreamProductAnalytics,
            ["form_started"] = StreamProductAnalytics,
            ["form_abandoned"] = StreamProductAnalytics,
            ["form_submitted"] = StreamProductAnalytics,
            ["search_performed"] = StreamProductAnalytics,
            ["search_results_returned"] = StreamProductAnalytics,
            ["search_no_results"] = StreamProductAnalytics,
            ["frontend_error"] = StreamProductAnalytics,
            ["client_error"] = StreamProductAnalytics,
            ["page_performance"] = StreamProductAnalytics,

            // Task workflows (authoritative server-side outcomes)
            ["task_created"] = StreamTaskWorkflows,
            ["task_updated"] = StreamTaskWorkflows,
            ["task_completed"] = StreamTaskWorkflows,
            ["task_reopened"] = StreamTaskWorkflows,
            ["task_archived"] = StreamTaskWorkflows,
            ["subtask_created"] = StreamTaskWorkflows,
            ["subtask_assigned"] = StreamTaskWorkflows,
            ["subtask_reassigned"] = StreamTaskWorkflows,
            ["subtask_submitted"] = StreamTaskWorkflows,
            ["subtask_submission_created"] = StreamTaskWorkflows,
            ["subtask_revision_requested"] = StreamTaskWorkflows,
            ["subtask_approved"] = StreamTaskWorkflows,
            ["invitation_sent"] = StreamTaskWorkflows,
            ["invitation_accepted"] = StreamTaskWorkflows,
            ["invitation_rejected"] = StreamTaskWorkflows,
            ["workspace_created"] = StreamTaskWorkflows,
            ["workspace_joined"] = StreamTaskWorkflows,
            ["workspace_left"] = StreamTaskWorkflows,
            ["participant_added"] = StreamTaskWorkflows,
            ["participant_removed"] = StreamTaskWorkflows,
            ["collaboration_started"] = StreamTaskWorkflows,
            ["user_registered"] = StreamTaskWorkflows,

            // System performance
            ["validation_failed"] = StreamSystemPerformance,
            ["api_request_completed"] = StreamSystemPerformance,
            ["api_request_failed"] = StreamSystemPerformance,
            ["background_job_completed"] = StreamSystemPerformance,
            ["background_job_failed"] = StreamSystemPerformance,
            ["worker_retry"] = StreamSystemPerformance,
            ["external_dependency_failure"] = StreamSystemPerformance,

            // Security & audit (separately governed stream, never ML-eligible)
            ["auth_login_succeeded"] = StreamSecurityAudit,
            ["auth_login_failed"] = StreamSecurityAudit,
            ["consent_updated"] = StreamSecurityAudit,
            ["dsar_export_requested"] = StreamSecurityAudit,
            ["dsar_export_downloaded"] = StreamSecurityAudit
        };

    public static readonly IReadOnlySet<string> AllowedSources = new HashSet<string>(StringComparer.Ordinal)
    {
        "web_client",
        "api_server",
        "background_worker"
    };

    public static readonly IReadOnlySet<string> AllowedPropertyKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "route",
        "previousRoute",
        "navigationSource",
        "feature",
        "formName",
        "searchScope",
        "searchCategory",
        "resultCount",
        "resultCountBucket",
        "durationMs",
        "durationBucket",
        "loadTimeMs",
        "ttfbMs",
        "fcpMs",
        "statusCode",
        "httpMethod",
        "endpointCategory",
        "errorCode",
        "errorCategory",
        "errorBoundary",
        "validationCategory",
        "taskId",
        "subTaskId",
        "workspaceId",
        "invitationId",
        "jobName",
        "dependency",
        "attempt",
        "language",
        "consentGranted",
        "policyVersion",
        "outcome",
        "role",
        "permission"
    };

    public static readonly IReadOnlySet<string> ForbiddenPropertyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "passwordHash",
        "passwordSalt",
        "token",
        "accessToken",
        "refreshToken",
        "cookie",
        "authorization",
        "email",
        "firstName",
        "lastName",
        "userName",
        "phoneNumber",
        "title",
        "description",
        "content",
        "message",
        "feedback",
        "query",
        "searchText",
        "fileName",
        "fileBytes"
    };

    public static string ComputePseudonym(string secretKey, string category, string rawValue)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secretKey);
        var dataBytes = Encoding.UTF8.GetBytes($"{category}:{rawValue}");
        return Convert.ToHexStringLower(HMACSHA256.HashData(keyBytes, dataBytes));
    }
}
