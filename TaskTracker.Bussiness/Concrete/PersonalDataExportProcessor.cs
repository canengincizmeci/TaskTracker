using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.Concrete;

public sealed class PersonalDataExportProcessor(
    TaskTrackerDbContext db,
    IPersonalDataExportStore store,
    IOptions<PersonalDataExportOptions> options,
    ILogger<PersonalDataExportProcessor> logger) : IPersonalDataExportProcessor
{
    private readonly PersonalDataExportOptions _options = options.Value;
    private readonly string _workerInstanceId = BuildWorkerInstanceId();

    private static string BuildWorkerInstanceId()
    {
        var raw = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        return raw.Length <= 48 ? raw : raw[..48];
    }

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var leaseUntil = now.AddSeconds(Math.Max(10, _options.LeaseSeconds));

        PersonalDataExportRequest? claimed;
        if (db.Database.IsNpgsql())
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            claimed = await db.PersonalDataExportRequests
                .FromSqlRaw(
                    """
                    SELECT *
                    FROM "PersonalDataExportRequests"
                    WHERE ("Status" = 'Pending' AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {0}))
                       OR ("Status" = 'Processing' AND "LeaseExpiresAtUtc" IS NOT NULL AND "LeaseExpiresAtUtc" <= {0})
                    ORDER BY "RequestedAtUtc" ASC
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED
                    """,
                    now)
                .FirstOrDefaultAsync(cancellationToken);

            if (claimed is null)
            {
                await tx.RollbackAsync(cancellationToken);
                return false;
            }

            MarkClaimed(claimed, now, leaseUntil);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        else
        {
            claimed = await db.PersonalDataExportRequests
                .Where(x => (x.Status == PersonalDataExportRequest.StatusPending &&
                             (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now)) ||
                            (x.Status == PersonalDataExportRequest.StatusProcessing &&
                             x.LeaseExpiresAtUtc != null && x.LeaseExpiresAtUtc <= now))
                .OrderBy(x => x.RequestedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            if (claimed is null)
                return false;

            MarkClaimed(claimed, now, leaseUntil);
            await db.SaveChangesAsync(cancellationToken);
        }

        try
        {
            var builder = new PersonalDataExportArchiveBuilder(db);
            var saved = await store.SaveAsync(
                (stream, ct) => builder.BuildZipAsync(claimed.UserId, claimed.Id, stream, ct),
                cancellationToken);

            var completedAt = DateTime.UtcNow;
            var current = await db.PersonalDataExportRequests
                .SingleOrDefaultAsync(x => x.Id == claimed.Id, cancellationToken);

            if (current is null ||
                current.Status != PersonalDataExportRequest.StatusProcessing ||
                current.LeaseOwner != _workerInstanceId)
            {
                store.Delete(saved.StorageKey);
                return true;
            }

            current.Status = PersonalDataExportRequest.StatusReady;
            current.CompletedAtUtc = completedAt;
            current.ExpiresAtUtc = completedAt.AddHours(Math.Max(1, _options.ArchiveLifetimeHours));
            current.StorageKey = saved.StorageKey;
            current.ArchiveSizeBytes = saved.SizeBytes;
            current.ArchiveSha256 = saved.Sha256;
            current.LeaseOwner = null;
            current.LeaseExpiresAtUtc = null;
            current.NextAttemptAtUtc = null;
            current.FailureCode = null;

            await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
            {
                ExportRequestId = current.Id,
                ActorUserId = current.UserId,
                EventType = PersonalDataExportAuditEvent.EventCompleted,
                OccurredAtUtc = completedAt
            }, cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            var failedAt = DateTime.UtcNow;
            var failureCode = ex is OperationCanceledException
                ? "cancelled_or_shutdown"
                : "export_generation_failed";

            logger.LogWarning(ex, "Personal data export processing failed for request {RequestId} (attempt {AttemptCount})",
                claimed.Id, claimed.AttemptCount);

            var current = await db.PersonalDataExportRequests
                .SingleOrDefaultAsync(x => x.Id == claimed.Id, CancellationToken.None);

            if (current is not null && current.Status == PersonalDataExportRequest.StatusProcessing)
            {
                current.LeaseOwner = null;
                current.LeaseExpiresAtUtc = null;
                current.FailureCode = failureCode;

                if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
                {
                    current.Status = PersonalDataExportRequest.StatusPending;
                    current.NextAttemptAtUtc = failedAt;
                }
                else if (current.AttemptCount >= Math.Max(1, _options.MaxAttempts))
                {
                    current.Status = PersonalDataExportRequest.StatusFailed;
                    current.NextAttemptAtUtc = null;
                    await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
                    {
                        ExportRequestId = current.Id,
                        ActorUserId = current.UserId,
                        EventType = PersonalDataExportAuditEvent.EventFailed,
                        DetailCode = failureCode,
                        OccurredAtUtc = failedAt
                    }, CancellationToken.None);
                }
                else
                {
                    var delaySeconds = Math.Min(300, Math.Pow(2, current.AttemptCount) * 5);
                    current.Status = PersonalDataExportRequest.StatusPending;
                    current.NextAttemptAtUtc = failedAt.AddSeconds(delaySeconds);
                }

                await db.SaveChangesAsync(CancellationToken.None);
            }

            return true;
        }
    }

    public async Task<int> ExpireReadyArchivesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var expired = await db.PersonalDataExportRequests
            .Where(x => x.Status == PersonalDataExportRequest.StatusReady &&
                        x.ExpiresAtUtc != null &&
                        x.ExpiresAtUtc <= now)
            .Take(25)
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
            return 0;

        foreach (var item in expired)
        {
            if (!string.IsNullOrEmpty(item.StorageKey))
            {
                try { store.Delete(item.StorageKey); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Could not delete expired export archive {RequestId}", item.Id);
                }
            }

            item.Status = PersonalDataExportRequest.StatusExpired;
            item.StorageKey = null;

            await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
            {
                ExportRequestId = item.Id,
                ActorUserId = item.UserId,
                EventType = PersonalDataExportAuditEvent.EventExpired,
                OccurredAtUtc = now
            }, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return expired.Count;
    }

    private void MarkClaimed(PersonalDataExportRequest request, DateTime now, DateTime leaseUntil)
    {
        request.Status = PersonalDataExportRequest.StatusProcessing;
        request.StartedAtUtc ??= now;
        request.AttemptCount += 1;
        request.LeaseOwner = _workerInstanceId;
        request.LeaseExpiresAtUtc = leaseUntil;

        db.PersonalDataExportAuditEvents.Add(new PersonalDataExportAuditEvent
        {
            ExportRequestId = request.Id,
            ActorUserId = request.UserId,
            EventType = PersonalDataExportAuditEvent.EventProcessingStarted,
            OccurredAtUtc = now
        });
    }
}
