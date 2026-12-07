using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.ProductAnalytics.Worker.Data;
using TaskTracker.ProductAnalytics.Worker.Data.Entities;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed record ProductAnalyticsEnvelope(
    Guid EventId,
    string Stream,
    string EventType,
    string SchemaVersion,
    DateTime OccurredAtUtc,
    DateTime ReceivedAtUtc,
    string Source,
    string? ActorPseudonym,
    string? SessionPseudonym,
    string? CorrelationId,
    string? ConsentPolicyVersion,
    string PayloadJson);

public sealed class ProductAnalyticsStore(NpgsqlDataSource dataSource)
{
    public async Task<bool> IngestAsync(ProductAnalyticsEnvelope envelope, CancellationToken cancellationToken = default)
    {
        if (!ProductAnalyticsTaxonomy.AllowedStreams.Contains(envelope.Stream) ||
            !ProductAnalyticsTaxonomy.EventStreamMap.TryGetValue(envelope.EventType, out var expectedStream) ||
            expectedStream != envelope.Stream ||
            envelope.SchemaVersion != ProductAnalyticsTaxonomy.CurrentSchemaVersion ||
            envelope.EventId == Guid.Empty)
        {
            throw new InvalidDataException($"Invalid product analytics envelope ({envelope.EventType} / {envelope.Stream}).");
        }

        // Defense-in-depth PII check on worker ingress
        using (var doc = JsonDocument.Parse(envelope.PayloadJson))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("PayloadJson must be a JSON object.");

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (ProductAnalyticsTaxonomy.ForbiddenPropertyKeys.Contains(prop.Name) ||
                    !ProductAnalyticsTaxonomy.AllowedPropertyKeys.Contains(prop.Name))
                {
                    throw new InvalidDataException($"Forbidden or unapproved payload property '{prop.Name}'.");
                }
            }
        }

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);

        await using (var receiptCmd = new NpgsqlCommand(
            """
            INSERT INTO product_analytics.event_receipts (event_id, stream, event_type, received_at_utc)
            VALUES (@event_id, @stream, @event_type, @received_at_utc)
            ON CONFLICT (event_id) DO NOTHING
            RETURNING event_id;
            """, conn, tx))
        {
            receiptCmd.Parameters.AddWithValue("event_id", envelope.EventId);
            receiptCmd.Parameters.AddWithValue("stream", envelope.Stream);
            receiptCmd.Parameters.AddWithValue("event_type", envelope.EventType);
            receiptCmd.Parameters.AddWithValue("received_at_utc", envelope.ReceivedAtUtc);

            var inserted = await receiptCmd.ExecuteScalarAsync(cancellationToken);
            if (inserted is null)
            {
                await tx.RollbackAsync(cancellationToken);
                return false; // Duplicate delivery safely ignored
            }
        }

        // Downstream consent-withdrawal fence: block any optional product_analytics event if consent was
        // withdrawn at or after its occurred_at_utc (even if consent was later re-granted).
        if (envelope.Stream == ProductAnalyticsTaxonomy.StreamProductAnalytics &&
            !string.IsNullOrWhiteSpace(envelope.ActorPseudonym))
        {
            await using var consentCmd = new NpgsqlCommand(
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM product_analytics.security_audit_events
                    WHERE event_type = 'consent_updated'
                      AND actor_pseudonym = @actor_pseudonym
                      AND occurred_at_utc >= @occurred_at_utc
                      AND properties->>'consentGranted' = 'false'
                );
                """, conn, tx);
            consentCmd.Parameters.AddWithValue("actor_pseudonym", envelope.ActorPseudonym);
            consentCmd.Parameters.AddWithValue("occurred_at_utc", envelope.OccurredAtUtc);
            var withdrawn = (bool)(await consentCmd.ExecuteScalarAsync(cancellationToken) ?? false);
            if (withdrawn)
            {
                await tx.CommitAsync(cancellationToken);
                return false;
            }
        }

        await using var db = new ProductAnalyticsDbContext(
            new DbContextOptionsBuilder<ProductAnalyticsDbContext>()
                .UseNpgsql(conn)
                .Options);
        await db.Database.UseTransactionAsync(tx, cancellationToken);

        if (envelope.Stream == ProductAnalyticsTaxonomy.StreamSecurityAudit)
        {
            db.SecurityAuditEvents.Add(new ProductAnalyticsSecurityAuditEvent
            {
                EventId = envelope.EventId,
                EventType = envelope.EventType,
                SchemaVersion = envelope.SchemaVersion,
                OccurredAtUtc = envelope.OccurredAtUtc,
                ReceivedAtUtc = envelope.ReceivedAtUtc,
                Source = envelope.Source,
                ActorPseudonym = envelope.ActorPseudonym,
                CorrelationId = envelope.CorrelationId,
                MlEligible = false,
                RetentionCategory = "security_audit",
                PropertiesJson = envelope.PayloadJson
            });
            await db.SaveChangesAsync(cancellationToken);

            // Reordered-delivery fence: if consent_updated=false arrived after an in-flight optional
            // product_analytics event from the withdrawn period, prune the recently ingested event.
            if (envelope.EventType == "consent_updated" &&
                !string.IsNullOrWhiteSpace(envelope.ActorPseudonym))
            {
                using var secDoc = JsonDocument.Parse(envelope.PayloadJson);
                if (secDoc.RootElement.TryGetProperty("consentGranted", out var cg) &&
                    string.Equals(cg.GetString(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    await using var fenceCmd = new NpgsqlCommand(
                        """
                        DELETE FROM product_analytics.events
                        WHERE stream = @pa_stream
                          AND actor_pseudonym = @actor_pseudonym
                          AND occurred_at_utc <= @occurred_at_utc
                          AND received_at_utc >= @occurred_at_utc - INTERVAL '5 minutes';
                        """, conn, tx);
                    fenceCmd.Parameters.AddWithValue("pa_stream", ProductAnalyticsTaxonomy.StreamProductAnalytics);
                    fenceCmd.Parameters.AddWithValue("actor_pseudonym", envelope.ActorPseudonym);
                    fenceCmd.Parameters.AddWithValue("occurred_at_utc", envelope.OccurredAtUtc);
                    await fenceCmd.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }
        else
        {
            db.Events.Add(new ProductAnalyticsEvent
            {
                EventId = envelope.EventId,
                Stream = envelope.Stream,
                EventType = envelope.EventType,
                SchemaVersion = envelope.SchemaVersion,
                OccurredAtUtc = envelope.OccurredAtUtc,
                ReceivedAtUtc = envelope.ReceivedAtUtc,
                Source = envelope.Source,
                ActorPseudonym = envelope.ActorPseudonym,
                SessionPseudonym = envelope.SessionPseudonym,
                CorrelationId = envelope.CorrelationId,
                ConsentPolicyVersion = envelope.ConsentPolicyVersion,
                MlEligible = false,
                RetentionCategory = envelope.Stream,
                PropertiesJson = envelope.PayloadJson
            });
            await db.SaveChangesAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(envelope.SessionPseudonym))
            {
                var isPageView = envelope.EventType == "page_view" ? 1 : 0;
                var isEnded = envelope.EventType == "session_ended";
                await using var sessCmd = new NpgsqlCommand(
                    """
                    INSERT INTO product_analytics.sessions (
                        session_pseudonym, actor_pseudonym, started_at_utc, last_activity_at_utc,
                        ended_at_utc, duration_seconds, page_view_count, event_count)
                    VALUES (
                        @session_pseudonym, @actor_pseudonym, @occurred_at_utc, @occurred_at_utc,
                        @ended_at_utc, 0, @pv, 1)
                    ON CONFLICT (session_pseudonym) DO UPDATE SET
                        actor_pseudonym = COALESCE(product_analytics.sessions.actor_pseudonym, EXCLUDED.actor_pseudonym),
                        last_activity_at_utc = GREATEST(product_analytics.sessions.last_activity_at_utc, EXCLUDED.last_activity_at_utc),
                        ended_at_utc = COALESCE(EXCLUDED.ended_at_utc, product_analytics.sessions.ended_at_utc),
                        duration_seconds = EXTRACT(EPOCH FROM (
                            GREATEST(product_analytics.sessions.last_activity_at_utc, EXCLUDED.last_activity_at_utc) -
                            LEAST(product_analytics.sessions.started_at_utc, EXCLUDED.started_at_utc))),
                        page_view_count = product_analytics.sessions.page_view_count + @pv,
                        event_count = product_analytics.sessions.event_count + 1;
                    """, conn, tx);
                sessCmd.Parameters.AddWithValue("session_pseudonym", envelope.SessionPseudonym);
                sessCmd.Parameters.AddWithValue("actor_pseudonym", (object?)envelope.ActorPseudonym ?? DBNull.Value);
                sessCmd.Parameters.AddWithValue("occurred_at_utc", envelope.OccurredAtUtc);
                sessCmd.Parameters.AddWithValue("ended_at_utc", isEnded ? envelope.OccurredAtUtc : DBNull.Value);
                sessCmd.Parameters.AddWithValue("pv", isPageView);
                await sessCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var dimensionKey = ExtractDimensionKey(envelope.PayloadJson);
            var isError = envelope.EventType is "api_request_failed" or "background_job_failed" or "frontend_error" or "external_dependency_failure" ? 1 : 0;

            await using var metricCmd = new NpgsqlCommand(
                """
                INSERT INTO product_analytics.daily_metrics (
                    metric_date, stream, event_type, dimension_key, event_count, error_count, updated_at_utc)
                VALUES (
                    @metric_date, @stream, @event_type, @dimension_key, 1, @err, NOW())
                ON CONFLICT (metric_date, stream, event_type, dimension_key) DO UPDATE SET
                    event_count = product_analytics.daily_metrics.event_count + 1,
                    error_count = product_analytics.daily_metrics.error_count + @err,
                    updated_at_utc = NOW();
                """, conn, tx);
            metricCmd.Parameters.AddWithValue("metric_date", DateOnly.FromDateTime(envelope.OccurredAtUtc));
            metricCmd.Parameters.AddWithValue("stream", envelope.Stream);
            metricCmd.Parameters.AddWithValue("event_type", envelope.EventType);
            metricCmd.Parameters.AddWithValue("dimension_key", dimensionKey);
            metricCmd.Parameters.AddWithValue("err", isError);
            await metricCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> RunRetentionHookAsync(int retentionDays, CancellationToken cancellationToken = default)
    {
        if (retentionDays <= 0)
            return 0;

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);

        int deleted;
        await using (var delCmd = new NpgsqlCommand(
            """
            DELETE FROM product_analytics.events
            WHERE occurred_at_utc < @cutoff;
            """, conn, tx))
        {
            delCmd.Parameters.AddWithValue("cutoff", cutoff);
            deleted = await delCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var runCmd = new NpgsqlCommand(
            """
            INSERT INTO product_analytics.retention_runs (run_id, executed_at_utc, deleted_raw_events, notes)
            VALUES (@run_id, NOW(), @deleted, @notes);
            """, conn, tx))
        {
            runCmd.Parameters.AddWithValue("run_id", Guid.NewGuid());
            runCmd.Parameters.AddWithValue("deleted", deleted);
            runCmd.Parameters.AddWithValue("notes", $"Raw events older than {retentionDays}d pruned; daily_metrics preserved.");
            await runCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return deleted;
    }

    private static string ExtractDimensionKey(string payloadJson)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        if (doc.RootElement.TryGetProperty("route", out var route) && route.ValueKind == JsonValueKind.String)
            return route.GetString() ?? "";
        if (doc.RootElement.TryGetProperty("feature", out var feature) && feature.ValueKind == JsonValueKind.String)
            return feature.GetString() ?? "";
        if (doc.RootElement.TryGetProperty("jobName", out var job) && job.ValueKind == JsonValueKind.String)
            return job.GetString() ?? "";
        return "";
    }
}
