using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

public sealed partial class ProductAnalyticsManager(
    TaskTrackerDbContext db,
    IConfiguration configuration,
    ILogger<ProductAnalyticsManager> logger) : IProductAnalyticsService
{
    public const string ConsentUpdatedMessage = "Product analytics preference updated.";
    public const string InvalidAnalyticsEventMessage = "One or more analytics events failed validation.";

    private static readonly ProductAnalyticsIngestBatchDtoValidator BatchValidator = new();
    private static readonly UpdateProductAnalyticsConsentDtoValidator ConsentValidator = new();

    private string PseudonymKey =>
        configuration["ProductAnalytics:PseudonymizationSecret"]
        ?? configuration["ProductAnalytics:PseudonymKey"]
        ?? configuration["TokenOptions:SecurityKey"]
        ?? "tasktracker-default-pa-pseudonym-key";

    public async Task<IDataResult<ProductAnalyticsConsentDto>> GetConsentAsync(
        int userId,
        CancellationToken cancellationToken = default)
    {
        var latest = await db.UserProductAnalyticsConsentEvents
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.Scope == UserProductAnalyticsConsentEvent.ScopeProductUsage)
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var granted = latest is { Granted: true, PolicyVersion: UserProductAnalyticsConsentEvent.CurrentPolicyVersion };
        return new SuccessDataResult<ProductAnalyticsConsentDto>(new ProductAnalyticsConsentDto(
            UserProductAnalyticsConsentEvent.ScopeProductUsage,
            granted,
            UserProductAnalyticsConsentEvent.CurrentPolicyVersion,
            latest?.PolicyVersion,
            latest?.OccurredAtUtc));
    }

    public async Task<IDataResult<ProductAnalyticsConsentDto>> UpdateConsentAsync(
        int userId,
        UpdateProductAnalyticsConsentDto dto,
        CancellationToken cancellationToken = default)
    {
        var validation = await ConsentValidator.ValidateAsync(dto, cancellationToken);
        if (!validation.IsValid)
            return new ErrorDataResult<ProductAnalyticsConsentDto>(validation.Errors[0].ErrorMessage);

        var now = DateTime.UtcNow;
        var ev = new UserProductAnalyticsConsentEvent
        {
            UserId = userId,
            Scope = UserProductAnalyticsConsentEvent.ScopeProductUsage,
            Granted = dto.Granted,
            PolicyVersion = dto.PolicyVersion.Trim(),
            Source = UserProductAnalyticsConsentEvent.SourcePrivacyCenter,
            OccurredAtUtc = now
        };

        await db.UserProductAnalyticsConsentEvents.AddAsync(ev, cancellationToken);

        if (!dto.Granted)
        {
            var actorPseudo = ProductAnalyticsTaxonomy.ComputePseudonym(PseudonymKey, "actor", userId.ToString());
            var pendingOptional = await db.ProductAnalyticsOutboxMessages
                .Where(x =>
                    x.Stream == ProductAnalyticsTaxonomy.StreamProductAnalytics &&
                    x.ActorPseudonym == actorPseudo &&
                    x.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusPending)
                .ToListAsync(cancellationToken);

            foreach (var pending in pendingOptional)
            {
                pending.DeliveryStatus = ProductAnalyticsOutboxMessage.StatusDead;
                pending.LockedUntilUtc = null;
                pending.LastError = ProductAnalyticsOutboxMessage.SuppressedReasonConsentWithdrawn;
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        // Emit security_audit event for consent change (separately governed stream)
        await EmitAuthoritativeAsync(
            "consent_updated",
            userId,
            null,
            new Dictionary<string, string?>
            {
                ["consentGranted"] = dto.Granted ? "true" : "false",
                ["policyVersion"] = ev.PolicyVersion
            },
            cancellationToken);

        return new SuccessDataResult<ProductAnalyticsConsentDto>(
            new ProductAnalyticsConsentDto(
                UserProductAnalyticsConsentEvent.ScopeProductUsage,
                dto.Granted,
                UserProductAnalyticsConsentEvent.CurrentPolicyVersion,
                ev.PolicyVersion,
                now),
            ConsentUpdatedMessage);
    }

    public async Task<IDataResult<ProductAnalyticsIngestResultDto>> IngestBatchAsync(
        int userId,
        ProductAnalyticsIngestBatchDto dto,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        var validation = await BatchValidator.ValidateAsync(dto, cancellationToken);
        if (!validation.IsValid)
            return new ErrorDataResult<ProductAnalyticsIngestResultDto>(validation.Errors[0].ErrorMessage);

        var consent = (await GetConsentAsync(userId, cancellationToken)).Data;
        if (!consent.Granted)
        {
            return new SuccessDataResult<ProductAnalyticsIngestResultDto>(
                new ProductAnalyticsIngestResultDto(0, dto.Events.Count, 0));
        }

        var eventIds = dto.Events.Select(e => e.EventId).Distinct().ToArray();
        var existingIds = await db.ProductAnalyticsOutboxMessages
            .AsNoTracking()
            .Where(x => eventIds.Contains(x.EventId))
            .Select(x => x.EventId)
            .ToHashSetAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var actorPseudo = ProductAnalyticsTaxonomy.ComputePseudonym(PseudonymKey, "actor", userId.ToString());
        var accepted = 0;
        var duplicates = 0;

        foreach (var item in dto.Events)
        {
            if (!existingIds.Add(item.EventId))
            {
                duplicates++;
                continue;
            }

            var sessionPseudo = string.IsNullOrWhiteSpace(item.SessionId)
                ? null
                : ProductAnalyticsTaxonomy.ComputePseudonym(PseudonymKey, "session", item.SessionId.Trim());

            db.ProductAnalyticsOutboxMessages.Add(new ProductAnalyticsOutboxMessage
            {
                EventId = item.EventId,
                Stream = item.Stream,
                EventType = item.EventType,
                SchemaVersion = item.SchemaVersion,
                OccurredAtUtc = item.OccurredAtUtc.ToUniversalTime(),
                ReceivedAtUtc = now,
                Source = item.Source,
                ActorPseudonym = actorPseudo,
                SessionPseudonym = sessionPseudo,
                CorrelationId = item.CorrelationId ?? correlationId,
                ConsentPolicyVersion = consent.PolicyVersion,
                PayloadJson = JsonSerializer.Serialize(item.Properties),
                DeliveryStatus = ProductAnalyticsOutboxMessage.StatusPending,
                AttemptCount = 0
            });
            accepted++;
        }

        if (accepted > 0)
            await db.SaveChangesAsync(cancellationToken);

        return new SuccessDataResult<ProductAnalyticsIngestResultDto>(
            new ProductAnalyticsIngestResultDto(accepted, 0, duplicates));
    }

    public async Task EmitAuthoritativeAsync(
        string eventType,
        int? actorUserId,
        string? correlationId,
        IReadOnlyDictionary<string, string?>? properties = null,
        CancellationToken cancellationToken = default)
    {
        if (!ProductAnalyticsTaxonomy.EventStreamMap.TryGetValue(eventType, out var stream))
            return;

        try
        {
            var safeProps = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (properties is not null)
            {
                foreach (var kvp in properties)
                {
                    if (ProductAnalyticsTaxonomy.AllowedPropertyKeys.Contains(kvp.Key) &&
                        !ProductAnalyticsTaxonomy.ForbiddenPropertyKeys.Contains(kvp.Key))
                    {
                        safeProps[kvp.Key] = kvp.Value is { Length: > 128 }
                            ? kvp.Value[..128]
                            : kvp.Value;
                    }
                }
            }

            var now = DateTime.UtcNow;
            var actorPseudo = actorUserId is > 0
                ? ProductAnalyticsTaxonomy.ComputePseudonym(PseudonymKey, "actor", actorUserId.Value.ToString())
                : null;

            db.ProductAnalyticsOutboxMessages.Add(new ProductAnalyticsOutboxMessage
            {
                EventId = Guid.NewGuid(),
                Stream = stream,
                EventType = eventType,
                SchemaVersion = ProductAnalyticsTaxonomy.CurrentSchemaVersion,
                OccurredAtUtc = now,
                ReceivedAtUtc = now,
                Source = "api_server",
                ActorPseudonym = actorPseudo,
                SessionPseudonym = null,
                CorrelationId = correlationId is { Length: > 64 } ? correlationId[..64] : correlationId,
                ConsentPolicyVersion = null,
                PayloadJson = JsonSerializer.Serialize(safeProps),
                DeliveryStatus = ProductAnalyticsOutboxMessage.StatusPending,
                AttemptCount = 0
            });

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never fail a core business transaction because telemetry outbox failed
            logger.LogWarning(ex, "Failed to enqueue authoritative product analytics event {EventType}", eventType);
        }
    }

    public async Task EmitSessionEndedAsync(
        int userId,
        Guid sessionId,
        string outcome,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0 || sessionId == Guid.Empty)
            return;

        try
        {
            var consent = (await GetConsentAsync(userId, cancellationToken)).Data;
            if (!consent.Granted)
                return;

            // Deterministic EventId guarantees at most one session_ended per sessionId across retries/races.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"session_ended:{sessionId:D}"));
            var eventId = new Guid(hash.AsSpan(0, 16));

            var alreadyQueued = await db.ProductAnalyticsOutboxMessages
                .AsNoTracking()
                .AnyAsync(x => x.EventId == eventId, cancellationToken);
            if (alreadyQueued)
                return;

            var safeOutcome = outcome switch
            {
                "explicit_logout" or "expired" or "browser_closed" => outcome,
                _ => "ended"
            };

            var now = DateTime.UtcNow;
            var actorPseudo = ProductAnalyticsTaxonomy.ComputePseudonym(PseudonymKey, "actor", userId.ToString());
            var sessionPseudo = ProductAnalyticsTaxonomy.ComputePseudonym(PseudonymKey, "session", sessionId.ToString("D"));

            db.ProductAnalyticsOutboxMessages.Add(new ProductAnalyticsOutboxMessage
            {
                EventId = eventId,
                Stream = ProductAnalyticsTaxonomy.StreamProductAnalytics,
                EventType = "session_ended",
                SchemaVersion = ProductAnalyticsTaxonomy.CurrentSchemaVersion,
                OccurredAtUtc = now,
                ReceivedAtUtc = now,
                Source = "api_server",
                ActorPseudonym = actorPseudo,
                SessionPseudonym = sessionPseudo,
                CorrelationId = null,
                ConsentPolicyVersion = consent.PolicyVersion,
                PayloadJson = JsonSerializer.Serialize(new Dictionary<string, string?> { ["outcome"] = safeOutcome }),
                DeliveryStatus = ProductAnalyticsOutboxMessage.StatusPending,
                AttemptCount = 0
            });

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to enqueue session_ended analytics event for session {SessionId}", sessionId);
        }
    }

    public async Task<IDataResult<ProductAnalyticsAdminSummaryDto>> GetAdminSummaryAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var end = (toUtc ?? DateTime.UtcNow).ToUniversalTime();
        var start = (fromUtc ?? end.AddDays(-7)).ToUniversalTime();
        if (start > end)
            start = end.AddDays(-7);

        var connString = configuration.GetConnectionString("ProductAnalyticsPostgreSql");
        if (string.IsNullOrWhiteSpace(connString))
        {
            return new SuccessDataResult<ProductAnalyticsAdminSummaryDto>(
                EmptySummary(start, end, configured: false));
        }

        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync(cancellationToken);

        var dayAgo = end.AddDays(-1);
        var weekAgo = end.AddDays(-7);
        var monthAgo = end.AddDays(-30);

        async Task<int> ScalarIntAsync(string sql, Action<NpgsqlCommand>? bind = null)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            bind?.Invoke(cmd);
            var res = await cmd.ExecuteScalarAsync(cancellationToken);
            return res is null or DBNull ? 0 : Convert.ToInt32(res);
        }

        var dau = await ScalarIntAsync(
            "SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE actor_pseudonym IS NOT NULL AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", dayAgo); c.Parameters.AddWithValue("e", end); });
        var wau = await ScalarIntAsync(
            "SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE actor_pseudonym IS NOT NULL AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", weekAgo); c.Parameters.AddWithValue("e", end); });
        var mau = await ScalarIntAsync(
            "SELECT COUNT(DISTINCT actor_pseudonym) FROM product_analytics.events WHERE actor_pseudonym IS NOT NULL AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", monthAgo); c.Parameters.AddWithValue("e", end); });

        var newRegs = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'user_registered' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        var sessionCount = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.sessions WHERE started_at_utc >= @s AND started_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        double avgSessionDuration = 0;
        await using (var durCmd = new NpgsqlCommand(
            "SELECT COALESCE(AVG(duration_seconds), 0) FROM product_analytics.sessions WHERE started_at_utc >= @s AND started_at_utc <= @e", conn))
        {
            durCmd.Parameters.AddWithValue("s", start);
            durCmd.Parameters.AddWithValue("e", end);
            avgSessionDuration = Convert.ToDouble(await durCmd.ExecuteScalarAsync(cancellationToken));
        }

        var pageViews = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'page_view' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        var topPages = new List<ProductAnalyticsCountItemDto>();
        await using (var pagesCmd = new NpgsqlCommand(
            """
            SELECT COALESCE(properties->>'route', '(unknown)') AS k, COUNT(*)::int AS c
            FROM product_analytics.events
            WHERE event_type = 'page_view' AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY k ORDER BY c DESC LIMIT 8
            """, conn))
        {
            pagesCmd.Parameters.AddWithValue("s", start);
            pagesCmd.Parameters.AddWithValue("e", end);
            await using var reader = await pagesCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                topPages.Add(new ProductAnalyticsCountItemDto(reader.GetString(0), reader.GetInt32(1)));
        }

        var featureAdoption = new List<ProductAnalyticsCountItemDto>();
        await using (var featCmd = new NpgsqlCommand(
            """
            SELECT COALESCE(properties->>'feature', '(unknown)') AS k, COUNT(*)::int AS c
            FROM product_analytics.events
            WHERE event_type = 'feature_used' AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            GROUP BY k ORDER BY c DESC LIMIT 8
            """, conn))
        {
            featCmd.Parameters.AddWithValue("s", start);
            featCmd.Parameters.AddWithValue("e", end);
            await using var reader = await featCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                featureAdoption.Add(new ProductAnalyticsCountItemDto(reader.GetString(0), reader.GetInt32(1)));
        }

        var tasksCreated = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'task_created' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var tasksCompleted = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'task_completed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var subTasksCreated = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'subtask_created' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var subTasksApproved = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'subtask_approved' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var invSent = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'invitation_sent' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var invAccepted = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'invitation_accepted' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        var apiOk = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'api_request_completed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var apiErr = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'api_request_failed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var apiTotal = apiOk + apiErr;

        double p50 = 0, p95 = 0, p99 = 0;
        await using (var latCmd = new NpgsqlCommand(
            """
            SELECT
                COALESCE(percentile_cont(0.50) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision), 0),
                COALESCE(percentile_cont(0.95) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision), 0),
                COALESCE(percentile_cont(0.99) WITHIN GROUP (ORDER BY (properties->>'durationMs')::double precision), 0)
            FROM product_analytics.events
            WHERE event_type IN ('api_request_completed', 'api_request_failed')
              AND (properties->>'durationMs') ~ '^[0-9]+(\.[0-9]+)?$'
              AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            """, conn))
        {
            latCmd.Parameters.AddWithValue("s", start);
            latCmd.Parameters.AddWithValue("e", end);
            await using var r = await latCmd.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                p50 = r.GetDouble(0);
                p95 = r.GetDouble(1);
                p99 = r.GetDouble(2);
            }
        }

        var workerRetries = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'worker_retry' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var workerFailures = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type IN ('background_job_failed', 'external_dependency_failure') AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        var returningUsers = await ScalarIntAsync(
            """
            SELECT COUNT(*) FROM (
                SELECT actor_pseudonym
                FROM product_analytics.events
                WHERE actor_pseudonym IS NOT NULL AND occurred_at_utc >= @s AND occurred_at_utc <= @e
                GROUP BY actor_pseudonym
                HAVING COUNT(DISTINCT DATE(occurred_at_utc AT TIME ZONE 'UTC')) >= 2
                    OR EXISTS (
                        SELECT 1 FROM product_analytics.events prior
                        WHERE prior.actor_pseudonym = product_analytics.events.actor_pseudonym
                          AND prior.occurred_at_utc < @s
                    )
            ) r
            """,
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        var collabCount = await ScalarIntAsync(
            """
            SELECT COUNT(*) FROM product_analytics.events
            WHERE event_type IN (
                'invitation_sent', 'invitation_accepted', 'invitation_rejected',
                'workspace_created', 'workspace_joined', 'workspace_left',
                'participant_added', 'participant_removed')
              AND occurred_at_utc >= @s AND occurred_at_utc <= @e
            """,
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        var searchCount = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'search_performed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var searchNoResults = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'search_no_results' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var validationFailures = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type = 'validation_failed' AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });
        var clientErrors = await ScalarIntAsync(
            "SELECT COUNT(*) FROM product_analytics.events WHERE event_type IN ('client_error', 'frontend_error') AND occurred_at_utc >= @s AND occurred_at_utc <= @e",
            c => { c.Parameters.AddWithValue("s", start); c.Parameters.AddWithValue("e", end); });

        return new SuccessDataResult<ProductAnalyticsAdminSummaryDto>(new ProductAnalyticsAdminSummaryDto(
            start,
            end,
            true,
            dau,
            wau,
            mau,
            newRegs,
            returningUsers,
            sessionCount,
            Math.Round(avgSessionDuration, 2),
            pageViews,
            topPages,
            featureAdoption,
            tasksCreated,
            tasksCompleted,
            tasksCreated == 0 ? null : Math.Round(tasksCompleted / (double)tasksCreated, 4),
            subTasksCreated,
            subTasksApproved,
            subTasksCreated == 0 ? null : Math.Round(subTasksApproved / (double)subTasksCreated, 4),
            invSent,
            invAccepted,
            collabCount,
            searchCount,
            searchNoResults,
            apiTotal,
            apiErr,
            apiTotal == 0 ? null : Math.Round(apiErr / (double)apiTotal, 4),
            validationFailures,
            clientErrors,
            Math.Round(p50, 2),
            Math.Round(p95, 2),
            Math.Round(p99, 2),
            workerRetries,
            workerFailures));
    }

    private static ProductAnalyticsAdminSummaryDto EmptySummary(DateTime start, DateTime end, bool configured) =>
        new(start, end, configured, 0, 0, 0, 0, 0, 0, 0, 0, [], [], 0, 0, null, 0, 0, null, 0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, 0);
}
