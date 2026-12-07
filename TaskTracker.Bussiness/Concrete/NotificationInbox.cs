using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

public sealed class NotificationInbox(TaskTrackerDbContext db)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    public async Task<NotificationPageDto?> ReadPageAsync(int userId, int pageSize, int? beforeId, CancellationToken ct)
    {
        if (pageSize is < 1 or > MaxPageSize || beforeId is <= 0) return null;

        var owned = db.Notifications.AsNoTracking().Where(item => item.UserId == userId);
        if (beforeId is int id)
        {
            var cursor = await owned.Where(item => item.Id == id)
                .Select(item => new { item.CreatedAt, item.Id }).SingleOrDefaultAsync(ct);
            if (cursor is null) return null;
            owned = owned.Where(item => item.CreatedAt < cursor.CreatedAt ||
                item.CreatedAt == cursor.CreatedAt && item.Id < cursor.Id);
        }

        var rows = await owned.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
            .Take(pageSize + 1).ToListAsync(ct);
        int? next = rows.Count > pageSize ? rows[pageSize - 1].Id : null;
        return new NotificationPageDto(rows.Take(pageSize).Select(NotificationManager.Map).ToArray(), next);
    }

    public Task<int> UnreadCountAsync(int userId, CancellationToken ct) =>
        db.Notifications.CountAsync(item => item.UserId == userId && !item.IsRead, ct);

    public Task<int> MarkAllAsReadAsync(int userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return db.Notifications.Where(item => item.UserId == userId && !item.IsRead)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.IsRead, true)
                .SetProperty(item => item.ReadAt, now), ct);
    }
}
