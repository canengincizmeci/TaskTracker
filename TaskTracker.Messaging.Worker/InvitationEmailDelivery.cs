using System.Diagnostics;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Messaging;
using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Messaging.Worker;

public sealed class MessagingWorkerOptions
{
    public int SmtpTimeoutSeconds { get; set; } = 20;
    public int MaxDeliveryAttempts { get; set; } = 5;
    public int? DevelopmentDispatchAfterInvitationId { get; set; }
    public int[] DevelopmentQuarantinedInvitationIds { get; set; } = [];
    public string ClientBaseUrl { get; set; } = "http://localhost:5173";
}

public interface IInvitationMailTransport
{
    Task SendAsync(string email, string title, string inviter, string url, CancellationToken ct);
    Task SendAsync(string email, string title, string inviter, string url, CancellationToken ct, string? language) =>
        SendAsync(email, title, inviter, url, ct);
}

internal sealed class InvitationMailTransport(EmailManager email) : IInvitationMailTransport
{
    public Task SendAsync(string recipient, string title, string inviter, string url, CancellationToken ct) =>
        SendAsync(recipient, title, inviter, url, ct, null);

    public Task SendAsync(string recipient, string title, string inviter, string url, CancellationToken ct, string? language) =>
        email.SendTaskShareInvitationEmailAsync(recipient, title, inviter, url, ct, language);
}

public enum InvitationDisposition { Ack, DeadLetter }

public sealed class InvitationEmailDelivery(TaskTrackerDbContext db, IInvitationMailTransport mail,
    MessagingWorkerOptions options, MessagingMetrics metrics, ILogger<InvitationEmailDelivery> logger)
{
    public async Task<InvitationDisposition> ProcessAsync(TaskInvitationEmailRequestedV1 message, int attempt, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '65s'", ct);
        var rows = await db.BusinessOutboxMessages.FromSqlInterpolated($"""
            SELECT * FROM "BusinessOutboxMessages" WHERE "EventId" = {message.EventId} FOR UPDATE
            """).ToArrayAsync(ct);
        var item = rows.SingleOrDefault();
        if (item is null) return InvitationDisposition.Ack; // The invitation and its work were deleted.
        if (item.Envelope() != message || attempt > item.DeliveryAttempt) return InvitationDisposition.DeadLetter;
        if (attempt < item.DeliveryAttempt || item.DeliveryStatus is InvitationEmailDeliveryStatus.Sent or InvitationEmailDeliveryStatus.Skipped)
            return InvitationDisposition.Ack;
        if (item.DeliveryStatus == InvitationEmailDeliveryStatus.Dead) return InvitationDisposition.DeadLetter;
        if (item.InvitationId <= options.DevelopmentDispatchAfterInvitationId ||
            options.DevelopmentQuarantinedInvitationIds.Contains(item.InvitationId))
            return InvitationDisposition.DeadLetter;

        var now = await db.Database.SqlQueryRaw<DateTime>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
        var invitation = await db.TaskShareInvitations.AsNoTracking().Where(i => i.Id == message.InvitationId &&
                i.TaskRequestId == message.TaskId && i.InvitedUserId == message.InvitedUserId &&
                i.Status == TaskShareInvitationStatus.Pending && (i.ExpiresAt == null || i.ExpiresAt > now) &&
                i.TaskRequest.Activity && i.TaskRequest.DeletedAt == null && i.TaskRequest.WorkspaceId == null &&
                i.TaskRequest.Status != TaskStatus.Completed && i.TaskRequest.Status != TaskStatus.Cancelled &&
                i.InvitedByUserId == i.TaskRequest.OwnerId && i.InvitedByUser.Status && i.InvitedUser.Status &&
                (i.Permission == TaskPermission.View || i.Permission == TaskPermission.Edit))
            .Select(i => new { i.InvitedUser.Email, i.InvitedUser.PreferredLanguage, i.TaskRequest.Title, i.InvitedByUser.UserName })
            .SingleOrDefaultAsync(ct);

        var disposition = InvitationDisposition.Ack;
        if (invitation is null)
        {
            item.DeliveryStatus = InvitationEmailDeliveryStatus.Skipped;
        }
        else
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.SmtpTimeoutSeconds));
            var start = Stopwatch.GetTimestamp();
            try
            {
                await mail.SendAsync(invitation.Email, invitation.Title, invitation.UserName,
                    $"{options.ClientBaseUrl.TrimEnd('/')}/tasks/invitations/{message.InvitationId}", timeout.Token, invitation.PreferredLanguage);
                item.DeliveryStatus = InvitationEmailDeliveryStatus.Sent;
                item.LastErrorCode = null;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is SmtpException or IOException or TimeoutException or OperationCanceledException or FormatException or ArgumentException)
            {
                var permanent = ex is FormatException or ArgumentException ||
                    ex is SmtpException smtp && (int)smtp.StatusCode is >= 500 and <= 599;
                if (permanent || item.DeliveryAttempt + 1 >= options.MaxDeliveryAttempts)
                {
                    item.DeliveryStatus = InvitationEmailDeliveryStatus.Dead;
                    item.LastErrorCode = permanent ? "smtp_permanent" : "smtp_attempts_exhausted";
                    disposition = InvitationDisposition.DeadLetter;
                }
                else
                {
                    // Commit a new publish generation before acknowledging the old delivery.
                    item.DeliveryAttempt++;
                    item.AttemptCount = 0;
                    var failedAt = await db.Database.SqlQueryRaw<DateTime>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
                    item.NextAttemptAtUtc = failedAt + BusinessOutboxStore.RetryDelay(item.DeliveryAttempt);
                    item.PublishedAtUtc = null;
                    item.LeaseToken = null;
                    item.LockedUntilUtc = null;
                    item.LastErrorCode = "smtp_retry";
                }
            }
            finally { metrics.SmtpDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (item.DeliveryStatus == InvitationEmailDeliveryStatus.Pending) metrics.Retries.Add(1);
        logger.LogInformation("Invitation event {EventId} settled as {Status} (generation {Attempt})",
            message.EventId, item.DeliveryStatus, item.DeliveryAttempt);
        return disposition;
    }
}
