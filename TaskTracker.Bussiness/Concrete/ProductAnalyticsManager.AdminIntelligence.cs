using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

public sealed partial class ProductAnalyticsManager
{
    public const string ActiveUserDefinitionText =
        "Distinct pseudonymized users with >= 1 product_analytics or task_workflows event (excludes system_performance, security_audit, and health checks).";

    public const string RetentionPopulationLabel =
        "First observed consented product-analytics activity (UTC date), distinct from platform registration.";

    private const int MaxQueryRangeDays = 366;

    private string? ReadOnlyProductAnalyticsConnectionString =>
        configuration.GetConnectionString("ProductAnalyticsReadOnlyPostgreSql")
        ?? configuration.GetConnectionString("ProductAnalyticsPostgreSql");

    private static (bool Valid, DateTime StartUtc, DateTime EndUtc, string? Error) ValidateDateRange(
        DateTime? fromUtc,
        DateTime? toUtc,
        int defaultDays = 7)
    {
        var end = (toUtc ?? DateTime.UtcNow).ToUniversalTime();
        var start = (fromUtc ?? end.AddDays(-defaultDays)).ToUniversalTime();
        if (start >= end)
            return (false, start, end, "Start date must be earlier than end date.");
        if ((end - start).TotalDays > MaxQueryRangeDays)
            return (false, start, end, $"Date range cannot exceed {MaxQueryRangeDays} days.");
        return (true, start, end, null);
    }

    private async Task<NpgsqlConnection?> OpenReadOnlyAnalyticsConnectionAsync(CancellationToken ct)
    {
        var connStr = ReadOnlyProductAnalyticsConnectionString;
        if (string.IsNullOrWhiteSpace(connStr))
            return null;
        var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static async Task<int> ScalarIntAsync(
        NpgsqlConnection conn,
        string sql,
        CancellationToken ct,
        Action<NpgsqlCommand>? bind = null)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        bind?.Invoke(cmd);
        var res = await cmd.ExecuteScalarAsync(ct);
        return res is null or DBNull ? 0 : Convert.ToInt32(res);
    }

    private static async Task<double> ScalarDoubleAsync(
        NpgsqlConnection conn,
        string sql,
        CancellationToken ct,
        Action<NpgsqlCommand>? bind = null)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        bind?.Invoke(cmd);
        var res = await cmd.ExecuteScalarAsync(ct);
        return res is null or DBNull ? 0 : Convert.ToDouble(res);
    }

    private static void BindRange(NpgsqlCommand cmd, DateTime start, DateTime end)
    {
        cmd.Parameters.AddWithValue("s", start);
        cmd.Parameters.AddWithValue("e", end);
    }

    public async Task<IDataResult<AdminEngagementAnalyticsDto>> GetAdminEngagementAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc);
        if (!valid)
            return new ErrorDataResult<AdminEngagementAnalyticsDto>(error!);

        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
        {
            return new SuccessDataResult<AdminEngagementAnalyticsDto>(new AdminEngagementAnalyticsDto(
                start, end, false, ActiveUserDefinitionText,
                0, 0, 0, 0, 0, 0, null, 0, null, 0, 0, 0, 0, 0, 0, null, [], []));
        }

        const string activeFilter =
            "actor_pseudonym IS NOT NULL AND stream IN ('product_analytics', 'task_workflows')";

        var dau = await ScalarIntAsync(conn,
            $"SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE {activeFilter} AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, end.AddDays(-1), end));
        var wau = await ScalarIntAsync(conn,
            $"SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE {activeFilter} AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, end.AddDays(-7), end));
        var mau = await ScalarIntAsync(conn,
            $"SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE {activeFilter} AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, end.AddDays(-30), end));

        var consentedActiveUsers = await ScalarIntAsync(conn,
            $"SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE {activeFilter} AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        var platformRegistrations = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'user_registered' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        var returningUsers = await ScalarIntAsync(conn,
            $"""
            SELECT COUNT(*) FROM (
                SELECT actor_pseudonym
                FROM product_analytics.events
                WHERE {activeFilter} AND occurred_at_utc >= @s AND occurred_at_utc <= @e
                GROUP BY actor_pseudonym
                HAVING COUNT(DISTINCT DATE(occurred_at_utc AT TIME ZONE 'UTC')) >= 2
                    OR EXISTS (
                        SELECT 1 FROM product_analytics.events prior
                        WHERE prior.actor_pseudonym = product_analytics.events.actor_pseudonym
                          AND prior.stream IN ('product_analytics', 'task_workflows')
                          AND prior.occurred_at_utc < @s
                    )
            ) r
            """, cancellationToken, c => BindRange(c, start, end));

        var totalSessions = 0;
        double avgDuration = 0;
        double medianDuration = 0;
        var explicitEnded = 0;
        var observedOnly = 0;
        var inactivityEstimated = 0;

        await using (var sessCmd = new NpgsqlCommand(
            """
            SELECT
                COUNT(*)::int,
                COALESCE(AVG(duration_seconds), 0)::double precision,
                COALESCE(percentile_cont(0.50) WITHIN GROUP (ORDER BY duration_seconds), 0)::double precision,
                COUNT(*) FILTER (WHERE ended_at_utc IS NOT NULL)::int,
                COUNT(*) FILTER (WHERE ended_at_utc IS NULL AND last_activity_at_utc > started_at_utc)::int,
                COUNT(*) FILTER (WHERE ended_at_utc IS NULL AND last_activity_at_utc <= started_at_utc)::int
            FROM product_analytics.sessions
            WHERE started_at_utc >= @s AND started_at_utc <= @e
            """, conn))
        {
            BindRange(sessCmd, start, end);
            await using var r = await sessCmd.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                totalSessions = r.GetInt32(0);
                avgDuration = Math.Round(r.GetDouble(1), 2);
                medianDuration = Math.Round(r.GetDouble(2), 2);
                explicitEnded = r.GetInt32(3);
                observedOnly = r.GetInt32(4);
                inactivityEstimated = r.GetInt32(5);
            }
        }

        var pageViews = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'page_view' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        var topPages = new List<ProductAnalyticsCountItemDto>();
        await using (var pagesCmd = new NpgsqlCommand(
            """
            SELECT COALESCE(properties->>'route', '(unknown)') AS k, COUNT(*)::int AS c
            FROM product_analytics.events
            WHERE event_type = 'page_view' AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY k ORDER BY c DESC LIMIT 10
            """, conn))
        {
            BindRange(pagesCmd, start, end);
            await using var r = await pagesCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                topPages.Add(new ProductAnalyticsCountItemDto(r.GetString(0), r.GetInt32(1)));
        }

        var trend = new List<AnalyticsTimeSeriesPointDto>();
        await using (var trendCmd = new NpgsqlCommand(
            $"""
            SELECT TO_CHAR(DATE(occurred_at_utc AT TIME ZONE 'UTC'), 'YYYY-MM-DD') AS d,
                   COUNT(DISTINCT actor_pseudonym)::int AS c
            FROM product_analytics.events
            WHERE {activeFilter} AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY DATE(occurred_at_utc AT TIME ZONE 'UTC')
            ORDER BY DATE(occurred_at_utc AT TIME ZONE 'UTC') ASC
            """, conn))
        {
            BindRange(trendCmd, start, end);
            await using var r = await trendCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                trend.Add(new AnalyticsTimeSeriesPointDto(r.GetString(0), r.GetInt32(1)));
        }

        double? dauMau = mau == 0 ? null : Math.Round(dau / (double)mau, 4);
        double? sessionsPerUser = consentedActiveUsers == 0 ? null : Math.Round(totalSessions / (double)consentedActiveUsers, 2);
        double? pagesPerSession = totalSessions == 0 ? null : Math.Round(pageViews / (double)totalSessions, 2);

        return new SuccessDataResult<AdminEngagementAnalyticsDto>(new AdminEngagementAnalyticsDto(
            start, end, true, ActiveUserDefinitionText,
            platformRegistrations, consentedActiveUsers, dau, wau, mau, returningUsers, dauMau,
            totalSessions, sessionsPerUser, avgDuration, medianDuration,
            explicitEnded, observedOnly, inactivityEstimated,
            pageViews, pagesPerSession, topPages, trend));
    }

    public async Task<IDataResult<AdminFeatureAdoptionDto>> GetAdminFeatureAdoptionAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc);
        if (!valid)
            return new ErrorDataResult<AdminFeatureAdoptionDto>(error!);

        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
        {
            return new SuccessDataResult<AdminFeatureAdoptionDto>(
                new AdminFeatureAdoptionDto(start, end, false, 0, [], [], 0, 0, 0, null, null));
        }

        var consentedActiveUsers = await ScalarIntAsync(conn,
            "SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE actor_pseudonym IS NOT NULL AND stream = 'product_analytics' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        var features = new List<FeatureUsageRowDto>();
        await using (var featCmd = new NpgsqlCommand(
            """
            WITH scoped AS (
                SELECT COALESCE(properties->>'feature', '(unknown)') AS feature,
                       actor_pseudonym,
                       COUNT(*)::int AS uses
                FROM product_analytics.events
                WHERE event_type = 'feature_used'
                  AND occurred_at_utc >= @s AND occurred_at_utc <= @e
                GROUP BY feature, actor_pseudonym
            )
            SELECT feature,
                   SUM(uses)::int AS usage_count,
                   COUNT(DISTINCT actor_pseudonym) FILTER (WHERE actor_pseudonym IS NOT NULL)::int AS unique_users,
                   COUNT(*) FILTER (WHERE actor_pseudonym IS NOT NULL AND uses = 1)::int AS first_time_users,
                   COUNT(*) FILTER (WHERE actor_pseudonym IS NOT NULL AND uses >= 2)::int AS repeat_users
            FROM scoped
            GROUP BY feature
            ORDER BY usage_count DESC
            LIMIT 15
            """, conn))
        {
            BindRange(featCmd, start, end);
            await using var r = await featCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var unique = r.GetInt32(2);
                double? rate = consentedActiveUsers == 0 ? null : Math.Round(unique / (double)consentedActiveUsers, 4);
                features.Add(new FeatureUsageRowDto(r.GetString(0), r.GetInt32(1), unique, rate, r.GetInt32(3), r.GetInt32(4)));
            }
        }

        var trend = new List<AnalyticsTimeSeriesPointDto>();
        await using (var trendCmd = new NpgsqlCommand(
            """
            SELECT TO_CHAR(DATE(occurred_at_utc AT TIME ZONE 'UTC'), 'YYYY-MM-DD') AS d,
                   COUNT(*)::int AS c
            FROM product_analytics.events
            WHERE event_type = 'feature_used' AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY DATE(occurred_at_utc AT TIME ZONE 'UTC')
            ORDER BY DATE(occurred_at_utc AT TIME ZONE 'UTC') ASC
            """, conn))
        {
            BindRange(trendCmd, start, end);
            await using var r = await trendCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                trend.Add(new AnalyticsTimeSeriesPointDto(r.GetString(0), r.GetInt32(1)));
        }

        var searchCount = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'search_performed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var searchResults = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'search_results_returned' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var searchNoResults = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'search_no_results' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        double? resultRate = searchCount == 0 ? null : Math.Round(searchResults / (double)searchCount, 4);
        double? noResultRate = searchCount == 0 ? null : Math.Round(searchNoResults / (double)searchCount, 4);

        return new SuccessDataResult<AdminFeatureAdoptionDto>(new AdminFeatureAdoptionDto(
            start, end, true, consentedActiveUsers, features, trend,
            searchCount, searchResults, searchNoResults, resultRate, noResultRate));
    }

    public async Task<IDataResult<AdminWorkflowAnalyticsDto>> GetAdminWorkflowAnalyticsAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc);
        if (!valid)
            return new ErrorDataResult<AdminWorkflowAnalyticsDto>(error!);

        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
        {
            var unavail = new WorkflowTimingMetricDto("unavailable", false, null, 0, "Product Analytics store not configured.");
            return new SuccessDataResult<AdminWorkflowAnalyticsDto>(new AdminWorkflowAnalyticsDto(
                start, end, false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, 0, null,
                unavail, unavail, unavail));
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        await using (var cntCmd = new NpgsqlCommand(
            """
            SELECT event_type, COUNT(*)::int
            FROM product_analytics.events
            WHERE stream = 'task_workflows' AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY event_type
            """, conn))
        {
            BindRange(cntCmd, start, end);
            await using var r = await cntCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                counts[r.GetString(0)] = r.GetInt32(1);
        }

        int C(string key) => counts.GetValueOrDefault(key, 0);

        var tasksCreated = C("task_created");
        var tasksCompleted = C("task_completed");
        var tasksReopened = C("task_reopened");
        var tasksArchived = C("task_archived");
        var subCreated = C("subtask_created");
        var subAssigned = C("subtask_assigned");
        var subReassigned = C("subtask_reassigned");
        var subSubmitted = C("subtask_submitted");
        var subApproved = C("subtask_approved");
        var subRevisions = C("subtask_revision_requested");
        var invSent = C("invitation_sent");
        var invAccepted = C("invitation_accepted");
        var invRejected = C("invitation_rejected");
        var wsCreated = C("workspace_created");
        var wsJoined = C("workspace_joined");
        var wsLeft = C("workspace_left");
        var collabFreq = invSent + invAccepted + invRejected + wsCreated + wsJoined + wsLeft + C("participant_added") + C("participant_removed");

        double? taskActivityRatio = tasksCreated == 0 ? null : Math.Round(tasksCompleted / (double)tasksCreated, 4);
        double? revisionFreq = subSubmitted == 0 ? null : Math.Round(subRevisions / (double)subSubmitted, 4);

        // True task cohort completion rate (tasks created in [start, end] that also have a linked task_completed)
        var cohortTotal = 0;
        var cohortCompleted = 0;
        await using (var cohortCmd = new NpgsqlCommand(
            """
            WITH created AS (
                SELECT DISTINCT properties->>'taskId' AS task_id
                FROM product_analytics.events
                WHERE event_type = 'task_created'
                  AND properties->>'taskId' IS NOT NULL
                  AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            )
            SELECT COUNT(*)::int,
                   COUNT(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM product_analytics.events comp
                       WHERE comp.event_type = 'task_completed'
                         AND comp.properties->>'taskId' = created.task_id
                   ))::int
            FROM created
            """, conn))
        {
            BindRange(cohortCmd, start, end);
            await using var r = await cohortCmd.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                cohortTotal = r.GetInt32(0);
                cohortCompleted = r.GetInt32(1);
            }
        }
        double? taskCohortRate = cohortTotal == 0 ? null : Math.Round(cohortCompleted / (double)cohortTotal, 4);

        async Task<WorkflowTimingMetricDto> ComputeTimingAsync(string metricName, string startEvent, string endEvent, string idKey)
        {
            await using var cmd = new NpgsqlCommand(
                $"""
                WITH pairs AS (
                    SELECT EXTRACT(EPOCH FROM (MIN(e2.occurred_at_utc) - MIN(e1.occurred_at_utc))) AS secs
                    FROM product_analytics.events e1
                    JOIN product_analytics.events e2
                      ON e1.properties->>@idKey = e2.properties->>@idKey
                     AND e2.event_type = @endEv
                     AND e2.occurred_at_utc >= e1.occurred_at_utc
                    WHERE e1.event_type = @startEv
                      AND e1.properties->>@idKey IS NOT NULL
                      AND e1.occurred_at_utc >= @s AND e1.occurred_at_utc <= @e
                    GROUP BY e1.properties->>@idKey
                )
                SELECT COUNT(*)::int,
                       percentile_cont(0.50) WITHIN GROUP (ORDER BY secs)
                FROM pairs
                WHERE secs >= 0
                """, conn);
            BindRange(cmd, start, end);
            cmd.Parameters.AddWithValue("idKey", idKey);
            cmd.Parameters.AddWithValue("startEv", startEvent);
            cmd.Parameters.AddWithValue("endEv", endEvent);
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                var n = r.GetInt32(0);
                if (n > 0 && !r.IsDBNull(1))
                    return new WorkflowTimingMetricDto(metricName, true, Math.Round(r.GetDouble(1), 2), n, null);
            }
            return new WorkflowTimingMetricDto(metricName, false, null, 0, $"No linked {startEvent} -> {endEvent} pairs in selected range.");
        }

        var tTask = await ComputeTimingAsync("time_to_task_completion", "task_created", "task_completed", "taskId");
        var tFirstSub = await ComputeTimingAsync("time_to_first_submission", "subtask_created", "subtask_submitted", "subTaskId");
        var tApproval = await ComputeTimingAsync("time_to_approval", "subtask_submitted", "subtask_approved", "subTaskId");

        return new SuccessDataResult<AdminWorkflowAnalyticsDto>(new AdminWorkflowAnalyticsDto(
            start, end, true,
            tasksCreated, tasksCompleted, tasksReopened, tasksArchived,
            subCreated, subAssigned, subReassigned, subSubmitted, subApproved, subRevisions,
            invSent, invAccepted, invRejected, wsCreated, wsJoined, wsLeft, collabFreq,
            taskActivityRatio, taskCohortRate, cohortTotal, revisionFreq,
            tTask, tFirstSub, tApproval));
    }

    public async Task<IDataResult<AdminFunnelsDto>> GetAdminFunnelsAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int windowDays = 14,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc);
        if (!valid)
            return new ErrorDataResult<AdminFunnelsDto>(error!);

        var boundedWindow = Math.Clamp(windowDays, 1, 90);
        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
            return new SuccessDataResult<AdminFunnelsDto>(new AdminFunnelsDto(start, end, false, boundedWindow, []));

        async Task<AnalyticsFunnelDto> ComputeFunnelAsync(
            string key,
            string popLabel,
            string stream,
            (string StepKey, string EventType)[] steps)
        {
            var eventTypes = steps.Select(s => s.EventType).ToArray();
            var userEvents = new Dictionary<string, List<(string EventType, DateTime At)>>(StringComparer.Ordinal);
            await using (var cmd = new NpgsqlCommand(
                """
                SELECT actor_pseudonym, event_type, occurred_at_utc
                FROM product_analytics.events
                WHERE actor_pseudonym IS NOT NULL
                  AND stream = @stream
                  AND event_type = ANY(@types)
                  AND occurred_at_utc >= @s AND occurred_at_utc <= @eMax
                ORDER BY actor_pseudonym, occurred_at_utc ASC
                """, conn))
            {
                cmd.Parameters.AddWithValue("stream", stream);
                cmd.Parameters.AddWithValue("types", eventTypes);
                cmd.Parameters.AddWithValue("s", start);
                cmd.Parameters.AddWithValue("eMax", end.AddDays(boundedWindow));
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    var actor = r.GetString(0);
                    if (!userEvents.TryGetValue(actor, out var list))
                    {
                        list = [];
                        userEvents[actor] = list;
                    }
                    list.Add((r.GetString(1), r.GetDateTime(2)));
                }
            }

            var stepCounts = new int[steps.Length];
            var maxDelta = TimeSpan.FromDays(boundedWindow);

            foreach (var list in userEvents.Values)
            {
                var firstIdx = list.FindIndex(x => x.EventType == steps[0].EventType && x.At >= start && x.At <= end);
                if (firstIdx < 0) continue;

                var startTime = list[firstIdx].At;
                var lastTime = startTime;
                stepCounts[0]++;

                for (var sIdx = 1; sIdx < steps.Length; sIdx++)
                {
                    var next = list.FirstOrDefault(x =>
                        x.EventType == steps[sIdx].EventType &&
                        x.At >= lastTime &&
                        x.At - startTime <= maxDelta);
                    if (next == default) break;
                    lastTime = next.At;
                    stepCounts[sIdx]++;
                }
            }

            var resultSteps = new List<FunnelStepDto>(steps.Length);
            for (var i = 0; i < steps.Length; i++)
            {
                double? fromPrev = i == 0 ? 1.0 : (stepCounts[i - 1] == 0 ? null : Math.Round(stepCounts[i] / (double)stepCounts[i - 1], 4));
                double? fromStart = stepCounts[0] == 0 ? null : Math.Round(stepCounts[i] / (double)stepCounts[0], 4);
                resultSteps.Add(new FunnelStepDto(steps[i].StepKey, steps[i].EventType, stepCounts[i], fromPrev, fromStart));
            }

            return new AnalyticsFunnelDto(key, popLabel, boundedWindow, true, null, resultSteps);
        }

        var funnels = new List<AnalyticsFunnelDto>
        {
            await ComputeFunnelAsync(
                "workflow_activation",
                "Task-workflow actors (registration -> task -> subtask -> completion; excludes security_audit login stream)",
                ProductAnalyticsTaxonomy.StreamTaskWorkflows,
                [
                    ("registered", "user_registered"),
                    ("task_created", "task_created"),
                    ("subtask_created", "subtask_created"),
                    ("task_completed", "task_completed")
                ]),
            await ComputeFunnelAsync(
                "workspace_collaboration",
                "Task-workflow actors (workspace creation -> invitation sent -> accepted)",
                ProductAnalyticsTaxonomy.StreamTaskWorkflows,
                [
                    ("workspace_created", "workspace_created"),
                    ("invitation_sent", "invitation_sent"),
                    ("invitation_accepted", "invitation_accepted")
                ]),
            await ComputeFunnelAsync(
                "subtask_delivery",
                "Task-workflow actors (subtask assigned -> submitted -> approved)",
                ProductAnalyticsTaxonomy.StreamTaskWorkflows,
                [
                    ("subtask_assigned", "subtask_assigned"),
                    ("subtask_submitted", "subtask_submitted"),
                    ("subtask_approved", "subtask_approved")
                ]),
            await ComputeFunnelAsync(
                "feature_engagement",
                "Consented product-analytics users (feature_opened -> feature_used)",
                ProductAnalyticsTaxonomy.StreamProductAnalytics,
                [
                    ("feature_opened", "feature_opened"),
                    ("feature_used", "feature_used")
                ])
        };

        return new SuccessDataResult<AdminFunnelsDto>(new AdminFunnelsDto(start, end, true, boundedWindow, funnels));
    }

    public async Task<IDataResult<AdminRetentionDto>> GetAdminRetentionAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc, 30);
        if (!valid)
            return new ErrorDataResult<AdminRetentionDto>(error!);

        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
            return new SuccessDataResult<AdminRetentionDto>(new AdminRetentionDto(start, end, false, RetentionPopulationLabel, 0, []));

        var returning = await ScalarIntAsync(conn,
            """
            SELECT COUNT(*) FROM (
                SELECT actor_pseudonym
                FROM product_analytics.events
                WHERE actor_pseudonym IS NOT NULL
                  AND stream = 'product_analytics'
                  AND occurred_at_utc >= @s AND occurred_at_utc <= @e
                GROUP BY actor_pseudonym
                HAVING COUNT(DISTINCT DATE(occurred_at_utc AT TIME ZONE 'UTC')) >= 2
            ) r
            """, cancellationToken, c => BindRange(c, start, end));

        var cohorts = new List<RetentionCohortRowDto>();
        await using (var cmd = new NpgsqlCommand(
            """
            WITH first_seen AS (
                SELECT actor_pseudonym,
                       MIN(DATE(occurred_at_utc AT TIME ZONE 'UTC')) AS cohort_date
                FROM product_analytics.events
                WHERE actor_pseudonym IS NOT NULL
                  AND stream = 'product_analytics'
                GROUP BY actor_pseudonym
            ),
            activity_days AS (
                SELECT DISTINCT actor_pseudonym,
                       DATE(occurred_at_utc AT TIME ZONE 'UTC') AS act_date
                FROM product_analytics.events
                WHERE actor_pseudonym IS NOT NULL
                  AND stream = 'product_analytics'
            )
            SELECT
                TO_CHAR(fs.cohort_date, 'YYYY-MM-DD') AS cohort_label,
                COUNT(DISTINCT fs.actor_pseudonym)::int AS cohort_size,
                (fs.cohort_date + INTERVAL '1 day' <= (NOW() AT TIME ZONE 'UTC')::date) AS d1_mature,
                (fs.cohort_date + INTERVAL '7 days' <= (NOW() AT TIME ZONE 'UTC')::date) AS d7_mature,
                (fs.cohort_date + INTERVAL '30 days' <= (NOW() AT TIME ZONE 'UTC')::date) AS d30_mature,
                COUNT(DISTINCT CASE WHEN ad.act_date = fs.cohort_date + 1 THEN fs.actor_pseudonym END)::int AS d1_users,
                COUNT(DISTINCT CASE WHEN ad.act_date = fs.cohort_date + 7 THEN fs.actor_pseudonym END)::int AS d7_users,
                COUNT(DISTINCT CASE WHEN ad.act_date = fs.cohort_date + 30 THEN fs.actor_pseudonym END)::int AS d30_users,
                COUNT(DISTINCT CASE WHEN ad.act_date BETWEEN fs.cohort_date + 1 AND fs.cohort_date + 7 THEN fs.actor_pseudonym END)::int AS w1_users,
                COUNT(DISTINCT CASE WHEN ad.act_date BETWEEN fs.cohort_date + 8 AND fs.cohort_date + 14 THEN fs.actor_pseudonym END)::int AS w2_users,
                (fs.cohort_date + INTERVAL '14 days' <= (NOW() AT TIME ZONE 'UTC')::date) AS w2_mature
            FROM first_seen fs
            LEFT JOIN activity_days ad ON ad.actor_pseudonym = fs.actor_pseudonym
            WHERE fs.cohort_date >= DATE(@s AT TIME ZONE 'UTC')
              AND fs.cohort_date <= DATE(@e AT TIME ZONE 'UTC')
            GROUP BY fs.cohort_date
            ORDER BY fs.cohort_date DESC
            LIMIT 31
            """, conn))
        {
            BindRange(cmd, start, end);
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var size = r.GetInt32(1);
                var d1Mat = r.GetBoolean(2);
                var d7Mat = r.GetBoolean(3);
                var d30Mat = r.GetBoolean(4);
                var w2Mat = r.GetBoolean(10);

                double? Rate(bool mature, int retained) =>
                    !mature || size == 0 ? null : Math.Round(retained / (double)size, 4);

                cohorts.Add(new RetentionCohortRowDto(
                    r.GetString(0), size,
                    Rate(d1Mat, r.GetInt32(5)),
                    Rate(d7Mat, r.GetInt32(6)),
                    Rate(d30Mat, r.GetInt32(7)),
                    Rate(d7Mat, r.GetInt32(8)),
                    Rate(w2Mat, r.GetInt32(9)),
                    d1Mat, d7Mat, d30Mat));
            }
        }

        return new SuccessDataResult<AdminRetentionDto>(
            new AdminRetentionDto(start, end, true, RetentionPopulationLabel, returning, cohorts));
    }

    public async Task<IDataResult<AdminSystemPerformanceDto>> GetAdminSystemPerformanceAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc);
        if (!valid)
            return new ErrorDataResult<AdminSystemPerformanceDto>(error!);

        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
        {
            return new SuccessDataResult<AdminSystemPerformanceDto>(new AdminSystemPerformanceDto(
                start, end, false, 0, 0, 0, 0, 0, null, null, 0, 0, 0, [], 0, 0, [], 0, 0, 0));
        }

        var okCount = 0;
        var failCount = 0;
        var c4xx = 0;
        var c5xx = 0;
        double p50 = 0, p95 = 0, p99 = 0;

        await using (var reqCmd = new NpgsqlCommand(
            """
            SELECT
                COUNT(*) FILTER (WHERE event_type = 'api_request_completed')::int,
                COUNT(*) FILTER (WHERE event_type = 'api_request_failed')::int,
                COUNT(*) FILTER (WHERE (properties->>'statusCode') ~ '^[0-9]+$' AND (properties->>'statusCode')::int BETWEEN 400 AND 499)::int,
                COUNT(*) FILTER (WHERE (properties->>'statusCode') ~ '^[0-9]+$' AND (properties->>'statusCode')::int >= 500)::int,
                COALESCE(percentile_cont(0.50) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision)
                    FILTER (WHERE (properties->>'durationMs') ~ '^[0-9]+(\.[0-9]+)?$'), 0),
                COALESCE(percentile_cont(0.95) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision)
                    FILTER (WHERE (properties->>'durationMs') ~ '^[0-9]+(\.[0-9]+)?$'), 0),
                COALESCE(percentile_cont(0.99) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision)
                    FILTER (WHERE (properties->>'durationMs') ~ '^[0-9]+(\.[0-9]+)?$'), 0)
            FROM product_analytics.events
            WHERE event_type IN ('api_request_completed', 'api_request_failed', 'validation_failed')
              AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            """, conn))
        {
            BindRange(reqCmd, start, end);
            await using var r = await reqCmd.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                okCount = r.GetInt32(0);
                failCount = r.GetInt32(1);
                c4xx = r.GetInt32(2);
                c5xx = r.GetInt32(3);
                p50 = Math.Round(r.GetDouble(4), 2);
                p95 = Math.Round(r.GetDouble(5), 2);
                p99 = Math.Round(r.GetDouble(6), 2);
            }
        }

        var totalReq = okCount + failCount + c4xx;
        // Avoid double-counting 4xx inside okCount if validation_failed was separate from api_request_completed
        var reqVol = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type IN ('api_request_completed', 'api_request_failed', 'validation_failed') AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        var endpoints = new List<EndpointLatencyRowDto>();
        await using (var epCmd = new NpgsqlCommand(
            """
            SELECT
                COALESCE(properties->>'endpointCategory', '(unknown)') AS ep,
                COUNT(*)::int AS cnt,
                COUNT(*) FILTER (WHERE event_type IN ('api_request_failed', 'validation_failed'))::int AS err_cnt,
                COALESCE(percentile_cont(0.50) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision), 0),
                COALESCE(percentile_cont(0.95) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision), 0),
                COALESCE(percentile_cont(0.99) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision), 0)
            FROM product_analytics.events
            WHERE event_type IN ('api_request_completed', 'api_request_failed', 'validation_failed')
              AND (properties->>'durationMs') ~ '^[0-9]+(\.[0-9]+)?$'
              AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY ep
            ORDER BY cnt DESC
            LIMIT 15
            """, conn))
        {
            BindRange(epCmd, start, end);
            await using var r = await epCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                endpoints.Add(new EndpointLatencyRowDto(
                    r.GetString(0), r.GetInt32(1), r.GetInt32(2),
                    Math.Round(r.GetDouble(3), 2), Math.Round(r.GetDouble(4), 2), Math.Round(r.GetDouble(5), 2)));
            }
        }

        var pagePerf = new List<PagePerfBreakdownDto>();
        await using (var ppCmd = new NpgsqlCommand(
            """
            SELECT
                COALESCE(properties->>'navigationSource', 'unknown') AS nav_src,
                COUNT(*)::int AS cnt,
                COALESCE(percentile_cont(0.50) WITHIN GROUP (ORDER BY (properties->>'loadTimeMs')::double precision), 0),
                COALESCE(percentile_cont(0.95) WITHIN GROUP (ORDER BY (properties->>'loadTimeMs')::double precision), 0),
                percentile_cont(0.50) WITHIN GROUP (ORDER BY (properties->>'ttfbMs')::double precision)
                    FILTER (WHERE (properties->>'ttfbMs') ~ '^[0-9]+(\.[0-9]+)?$')
            FROM product_analytics.events
            WHERE event_type = 'page_performance'
              AND (properties->>'loadTimeMs') ~ '^[0-9]+(\.[0-9]+)?$'
              AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY nav_src
            ORDER BY cnt DESC
            """, conn))
        {
            BindRange(ppCmd, start, end);
            await using var r = await ppCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                pagePerf.Add(new PagePerfBreakdownDto(
                    r.GetString(0), r.GetInt32(1),
                    Math.Round(r.GetDouble(2), 2), Math.Round(r.GetDouble(3), 2),
                    r.IsDBNull(4) ? null : Math.Round(r.GetDouble(4), 2)));
            }
        }

        var feErr = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'frontend_error' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var cliErr = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'client_error' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var wRetries = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'worker_retry' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var wFailures = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'background_job_failed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var depFailures = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'external_dependency_failure' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        double? r4xx = reqVol == 0 ? null : Math.Round(c4xx / (double)reqVol, 4);
        double? r5xx = reqVol == 0 ? null : Math.Round(c5xx / (double)reqVol, 4);

        return new SuccessDataResult<AdminSystemPerformanceDto>(new AdminSystemPerformanceDto(
            start, end, true, reqVol, okCount, failCount, c4xx, c5xx, r4xx, r5xx,
            p50, p95, p99, endpoints, feErr, cliErr, pagePerf, wRetries, wFailures, depFailures));
    }

    public async Task<IDataResult<AdminSecurityAuditDto>> GetAdminSecurityAuditAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        string? eventType = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var (valid, start, end, error) = ValidateDateRange(fromUtc, toUtc);
        if (!valid)
            return new ErrorDataResult<AdminSecurityAuditDto>(error!);

        var normalizedType = string.IsNullOrWhiteSpace(eventType) ? null : eventType.Trim();
        if (normalizedType is not null &&
            (!ProductAnalyticsTaxonomy.EventStreamMap.TryGetValue(normalizedType, out var stream) ||
             stream != ProductAnalyticsTaxonomy.StreamSecurityAudit))
        {
            return new ErrorDataResult<AdminSecurityAuditDto>("Invalid security audit event type filter.");
        }

        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 50);

        await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
        if (conn is null)
            return new SuccessDataResult<AdminSecurityAuditDto>(new AdminSecurityAuditDto(start, end, false, 0, 0, 0, 0, 0, 0, safePage, safePageSize, []));

        var okLogins = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.security_audit_events WHERE event_type = 'auth_login_succeeded' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var failLogins = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.security_audit_events WHERE event_type = 'auth_login_failed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var consentChanges = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.security_audit_events WHERE event_type = 'consent_updated' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var dsarReq = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.security_audit_events WHERE event_type = 'dsar_export_requested' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));
        var dsarDl = await ScalarIntAsync(conn,
            "SELECT COUNT(*) FROM product_analytics.security_audit_events WHERE event_type = 'dsar_export_downloaded' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            cancellationToken, c => BindRange(c, start, end));

        var typeClause = normalizedType is null ? "" : " AND event_type = @et";
        var totalItems = await ScalarIntAsync(conn,
            $"""
            SELECT COUNT(*)
            FROM product_analytics.security_audit_events
            WHERE occurred_at_utc >= @s AND occurred_at_utc <= @e{typeClause}
            """,
            cancellationToken, c =>
            {
                BindRange(c, start, end);
                if (normalizedType is not null) c.Parameters.AddWithValue("et", normalizedType);
            });

        var items = new List<SecurityAuditItemDto>();
        await using (var listCmd = new NpgsqlCommand(
            $"""
            SELECT event_id,
                   event_type,
                   occurred_at_utc,
                   source,
                   COALESCE(properties->>'outcome', properties->>'consentGranted') AS safe_outcome
            FROM product_analytics.security_audit_events
            WHERE occurred_at_utc >= @s AND occurred_at_utc <= @e{typeClause}
            ORDER BY occurred_at_utc DESC
            LIMIT @lim OFFSET @off
            """, conn))
        {
            BindRange(listCmd, start, end);
            if (normalizedType is not null) listCmd.Parameters.AddWithValue("et", normalizedType);
            listCmd.Parameters.AddWithValue("lim", safePageSize);
            listCmd.Parameters.AddWithValue("off", (safePage - 1) * safePageSize);
            await using var r = await listCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                items.Add(new SecurityAuditItemDto(
                    r.GetGuid(0), r.GetString(1), r.GetDateTime(2), r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4)));
            }
        }

        return new SuccessDataResult<AdminSecurityAuditDto>(new AdminSecurityAuditDto(
            start, end, true, okLogins, failLogins, consentChanges, dsarReq, dsarDl,
            totalItems, safePage, safePageSize, items));
    }

    public async Task<IDataResult<AdminPipelineHealthDto>> GetAdminPipelineHealthAsync(
        CancellationToken cancellationToken = default)
    {
        var opConnected = false;
        var pending = 0;
        var published = 0;
        var failed = 0;
        var suppressed = 0;
        double? oldestPendingSec = null;

        try
        {
            opConnected = await db.Database.CanConnectAsync(cancellationToken);
            if (opConnected)
            {
                var grouped = await db.ProductAnalyticsOutboxMessages
                    .AsNoTracking()
                    .GroupBy(x => new
                    {
                        x.DeliveryStatus,
                        Suppressed = x.LastError == ProductAnalyticsOutboxMessage.SuppressedReasonConsentWithdrawn
                    })
                    .Select(g => new { g.Key.DeliveryStatus, g.Key.Suppressed, Count = g.Count() })
                    .ToListAsync(cancellationToken);

                foreach (var g in grouped)
                {
                    if (g.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusPending) pending += g.Count;
                    else if (g.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusPublished) published += g.Count;
                    else if (g.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusDead && g.Suppressed) suppressed += g.Count;
                    else if (g.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusDead) failed += g.Count;
                }

                if (pending > 0)
                {
                    var oldest = await db.ProductAnalyticsOutboxMessages
                        .AsNoTracking()
                        .Where(x => x.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusPending)
                        .MinAsync(x => (DateTime?)x.ReceivedAtUtc, cancellationToken);
                    if (oldest.HasValue)
                        oldestPendingSec = Math.Round(Math.Max(0, (DateTime.UtcNow - oldest.Value).TotalSeconds), 1);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Operational DB pipeline health check failed");
        }

        var paConnected = false;
        var totalReceipts = 0;
        DateTime? lastIngestedAt = null;
        var last24h = 0;

        try
        {
            await using var conn = await OpenReadOnlyAnalyticsConnectionAsync(cancellationToken);
            if (conn is not null)
            {
                paConnected = true;
                await using var cmd = new NpgsqlCommand(
                    """
                    SELECT COUNT(*)::int,
                           MAX(received_at_utc),
                           COUNT(*) FILTER (WHERE received_at_utc >= NOW() - INTERVAL '24 hours')::int
                    FROM product_analytics.event_receipts
                    """, conn);
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                if (await r.ReadAsync(cancellationToken))
                {
                    totalReceipts = r.GetInt32(0);
                    lastIngestedAt = r.IsDBNull(1) ? null : r.GetDateTime(1);
                    last24h = r.GetInt32(2);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Product Analytics DB pipeline health check failed");
        }

        var workerHealthy = opConnected && paConnected && (pending == 0 || (oldestPendingSec ?? 0) < 60);

        return new SuccessDataResult<AdminPipelineHealthDto>(new AdminPipelineHealthDto(
            opConnected,
            paConnected,
            pending,
            published,
            failed,
            suppressed,
            oldestPendingSec,
            totalReceipts,
            lastIngestedAt,
            last24h,
            workerHealthy,
            DuplicateEventCount: null,
            DeadLetterQueueCount: null,
            UnavailableMetricsNote: "RabbitMQ dead-letter queue depth and worker in-memory duplicate counts are not exposed to the API without broker management credentials."));
    }
}
