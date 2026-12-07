using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

public sealed class PersonalDataExportManager(
    TaskTrackerDbContext db,
    IPersonalDataExportStore store,
    IOptions<PersonalDataExportOptions> options) : IPersonalDataExportService
{
    public const string ExportNotFoundMessage = "Personal data export request was not found.";
    public const string ExportQuotaExceededMessage = "Daily personal data export request limit reached. Please try again later.";
    public const string ExportNotReadyMessage = "Personal data export archive is not ready for download.";
    public const string ExportExpiredMessage = "Personal data export archive has expired.";
    public const string ExportCannotCancelMessage = "Only pending personal data export requests can be cancelled.";
    public const string ExportCreatedMessage = "Personal data export request queued.";
    public const string ExportAlreadyActiveMessage = "An active personal data export request is already queued.";
    public const string ExportCancelledMessage = "Personal data export request cancelled.";

    private readonly PersonalDataExportOptions _options = options.Value;

    public async Task<IDataResult<PersonalDataExportRequestDto>> CreateRequestAsync(
        int userId,
        CancellationToken cancellationToken = default)
    {
        var existingActive = await db.PersonalDataExportRequests
            .AsNoTracking()
            .Where(x => x.UserId == userId &&
                        (x.Status == PersonalDataExportRequest.StatusPending ||
                         x.Status == PersonalDataExportRequest.StatusProcessing))
            .OrderByDescending(x => x.RequestedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingActive is not null)
        {
            return new SuccessDataResult<PersonalDataExportRequestDto>(
                Map(existingActive, DateTime.UtcNow),
                ExportAlreadyActiveMessage);
        }

        var now = DateTime.UtcNow;
        var windowStart = now.AddHours(-24);
        var recentCount = await db.PersonalDataExportRequests
            .AsNoTracking()
            .CountAsync(x => x.UserId == userId && x.RequestedAtUtc >= windowStart, cancellationToken);

        if (recentCount >= _options.MaxRequestsPer24Hours)
            return new ErrorDataResult<PersonalDataExportRequestDto>(ExportQuotaExceededMessage);

        var request = new PersonalDataExportRequest
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Status = PersonalDataExportRequest.StatusPending,
            SchemaVersion = PersonalDataExportRequest.CurrentSchemaVersion,
            RequestedAtUtc = now,
            AttemptCount = 0,
            Version = 1
        };

        var audit = new PersonalDataExportAuditEvent
        {
            ExportRequestId = request.Id,
            ActorUserId = userId,
            EventType = PersonalDataExportAuditEvent.EventRequested,
            OccurredAtUtc = now
        };

        await db.PersonalDataExportRequests.AddAsync(request, cancellationToken);
        await db.PersonalDataExportAuditEvents.AddAsync(audit, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(request).State = EntityState.Detached;
            db.Entry(audit).State = EntityState.Detached;

            var concurrent = await db.PersonalDataExportRequests
                .AsNoTracking()
                .Where(x => x.UserId == userId &&
                            (x.Status == PersonalDataExportRequest.StatusPending ||
                             x.Status == PersonalDataExportRequest.StatusProcessing))
                .OrderByDescending(x => x.RequestedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            if (concurrent is not null)
            {
                return new SuccessDataResult<PersonalDataExportRequestDto>(
                    Map(concurrent, now),
                    ExportAlreadyActiveMessage);
            }

            throw;
        }

        return new SuccessDataResult<PersonalDataExportRequestDto>(Map(request, now), ExportCreatedMessage);
    }

    public async Task<IDataResult<PersonalDataExportHistoryPageDto>> GetRequestsAsync(
        int userId,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var normalizedPage = Math.Max(1, page);
        var normalizedPageSize = Math.Clamp(pageSize, 1, 50);

        var query = db.PersonalDataExportRequests
            .AsNoTracking()
            .Where(x => x.UserId == userId);

        var totalCount = await query.CountAsync(cancellationToken);
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)normalizedPageSize);
        var now = DateTime.UtcNow;

        var rows = await query
            .OrderByDescending(x => x.RequestedAtUtc)
            .ThenByDescending(x => x.Id)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => Map(r, now)).ToArray();

        return new SuccessDataResult<PersonalDataExportHistoryPageDto>(
            new PersonalDataExportHistoryPageDto(normalizedPage, normalizedPageSize, totalCount, totalPages, items));
    }

    public async Task<IDataResult<PersonalDataExportRequestDto>> GetRequestAsync(
        int userId,
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        var request = await db.PersonalDataExportRequests
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == requestId && x.UserId == userId, cancellationToken);

        if (request is null)
            return new ErrorDataResult<PersonalDataExportRequestDto>(ExportNotFoundMessage);

        return new SuccessDataResult<PersonalDataExportRequestDto>(Map(request, DateTime.UtcNow));
    }

    public async Task<IDataResult<PersonalDataExportRequestDto>> CancelRequestAsync(
        int userId,
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        var request = await db.PersonalDataExportRequests
            .SingleOrDefaultAsync(x => x.Id == requestId && x.UserId == userId, cancellationToken);

        if (request is null)
            return new ErrorDataResult<PersonalDataExportRequestDto>(ExportNotFoundMessage);

        if (request.Status != PersonalDataExportRequest.StatusPending)
            return new ErrorDataResult<PersonalDataExportRequestDto>(ExportCannotCancelMessage);

        var now = DateTime.UtcNow;
        request.Status = PersonalDataExportRequest.StatusCancelled;
        request.CancelledAtUtc = now;

        await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
        {
            ExportRequestId = request.Id,
            ActorUserId = userId,
            EventType = PersonalDataExportAuditEvent.EventCancelled,
            OccurredAtUtc = now
        }, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        return new SuccessDataResult<PersonalDataExportRequestDto>(Map(request, now), ExportCancelledMessage);
    }

    public async Task<IDataResult<PersonalDataExportDownloadDto>> AuthorizeDownloadAsync(
        int userId,
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        var request = await db.PersonalDataExportRequests
            .SingleOrDefaultAsync(x => x.Id == requestId, cancellationToken);

        if (request is null)
            return new ErrorDataResult<PersonalDataExportDownloadDto>(ExportNotFoundMessage);

        var now = DateTime.UtcNow;

        if (request.UserId != userId)
        {
            await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
            {
                ExportRequestId = request.Id,
                ActorUserId = userId,
                EventType = PersonalDataExportAuditEvent.EventDownloadDenied,
                DetailCode = "not_owner",
                OccurredAtUtc = now
            }, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return new ErrorDataResult<PersonalDataExportDownloadDto>(ExportNotFoundMessage);
        }

        if (request.Status == PersonalDataExportRequest.StatusExpired ||
            (request.Status == PersonalDataExportRequest.StatusReady && request.ExpiresAtUtc is DateTime exp && exp <= now))
        {
            if (request.Status != PersonalDataExportRequest.StatusExpired)
            {
                if (!string.IsNullOrEmpty(request.StorageKey))
                    store.Delete(request.StorageKey);
                request.Status = PersonalDataExportRequest.StatusExpired;
                request.StorageKey = null;
                await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
                {
                    ExportRequestId = request.Id,
                    ActorUserId = userId,
                    EventType = PersonalDataExportAuditEvent.EventExpired,
                    OccurredAtUtc = now
                }, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }

            return new ErrorDataResult<PersonalDataExportDownloadDto>(ExportExpiredMessage);
        }

        if (request.Status != PersonalDataExportRequest.StatusReady ||
            string.IsNullOrEmpty(request.StorageKey) ||
            !store.Exists(request.StorageKey))
        {
            await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
            {
                ExportRequestId = request.Id,
                ActorUserId = userId,
                EventType = PersonalDataExportAuditEvent.EventDownloadDenied,
                DetailCode = "not_ready",
                OccurredAtUtc = now
            }, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return new ErrorDataResult<PersonalDataExportDownloadDto>(ExportNotReadyMessage);
        }

        var stream = store.OpenRead(request.StorageKey);

        await db.PersonalDataExportAuditEvents.AddAsync(new PersonalDataExportAuditEvent
        {
            ExportRequestId = request.Id,
            ActorUserId = userId,
            EventType = PersonalDataExportAuditEvent.EventDownloadAuthorized,
            OccurredAtUtc = now
        }, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return new SuccessDataResult<PersonalDataExportDownloadDto>(new PersonalDataExportDownloadDto
        {
            Content = stream,
            FileName = "tasktracker-personal-data-export.zip",
            Sha256 = request.ArchiveSha256 ?? string.Empty,
            SizeBytes = request.ArchiveSizeBytes ?? 0
        });
    }

    internal static PersonalDataExportRequestDto Map(PersonalDataExportRequest r, DateTime now)
    {
        var isExpired = r.Status == PersonalDataExportRequest.StatusExpired ||
                        (r.Status == PersonalDataExportRequest.StatusReady && r.ExpiresAtUtc is DateTime exp && exp <= now);
        var effectiveStatus = isExpired ? PersonalDataExportRequest.StatusExpired : r.Status;
        var canDownload = effectiveStatus == PersonalDataExportRequest.StatusReady && !string.IsNullOrEmpty(r.StorageKey);
        var canCancel = effectiveStatus == PersonalDataExportRequest.StatusPending;

        return new PersonalDataExportRequestDto(
            r.Id,
            effectiveStatus,
            r.SchemaVersion,
            r.RequestedAtUtc,
            r.StartedAtUtc,
            r.CompletedAtUtc,
            r.ExpiresAtUtc,
            r.CancelledAtUtc,
            r.AttemptCount,
            r.FailureCode,
            r.ArchiveSizeBytes,
            r.ArchiveSha256,
            canDownload,
            canCancel);
    }
}
