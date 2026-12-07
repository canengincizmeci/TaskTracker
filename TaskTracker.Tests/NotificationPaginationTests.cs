using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Tests;

public sealed class NotificationPaginationTests
{
    [PostgreSqlFact]
    public async Task Cursor_preserves_order_workspace_independent_ownership_and_count_across_arrivals()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var when = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var own = Enumerable.Range(0, 5).Select(_ => Notice(1, when)).ToArray();
        var other = Notice(2, when.AddMinutes(1));
        db.Notifications.AddRange(own.Append(other));
        await db.SaveChangesAsync();
        var inbox = new NotificationInbox(db);
        var first = Assert.IsType<TaskTracker.Entities.DTOs.NotificationPageDto>(await inbox.ReadPageAsync(1, 2, null, default));
        Assert.Equal(own.OrderByDescending(x => x.Id).Take(2).Select(x => x.Id), first.Items.Select(x => x.Id));
        var arrival = Notice(1, when.AddMinutes(1));
        db.Notifications.Add(arrival);
        await db.SaveChangesAsync();
        var second = (await inbox.ReadPageAsync(1, 2, first.NextBeforeId, default))!;
        var last = (await inbox.ReadPageAsync(1, 2, second.NextBeforeId, default))!;
        Assert.Null(last.NextBeforeId);
        Assert.Equal(own.OrderByDescending(x => x.Id).Select(x => x.Id),
            first.Items.Concat(second.Items).Concat(last.Items).Select(x => x.Id));
        Assert.Equal(arrival.Id, (await inbox.ReadPageAsync(1, 2, null, default))!.Items[0].Id);
        Assert.Equal(6, await inbox.UnreadCountAsync(1, default));
        Assert.Equal(6, await inbox.MarkAllAsReadAsync(1, default));
        Assert.Equal(0, await inbox.UnreadCountAsync(1, default));
        Assert.Equal(1, await inbox.UnreadCountAsync(2, default));
        Assert.Null(await inbox.ReadPageAsync(1, 2, other.Id, default));
        Assert.Empty((await inbox.ReadPageAsync(3, 2, null, default))!.Items);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(101, null)]
    [InlineData(int.MaxValue, null)]
    [InlineData(25, 0)]
    [InlineData(25, -1)]
    public async Task Invalid_paging_returns_a_structured_400(int pageSize, int? cursor)
    {
        using var database = new TestDatabase();
        using var db = database.CreateContext();
        var controller = new NotificationController(null!, new User());
        Assert.IsType<BadRequestObjectResult>(await controller.NotificationPage(new NotificationInbox(db), pageSize, cursor));
    }

    private static Notification Notice(int user, DateTime when) =>
        new() { UserId = user, Title = "Synthetic notification", Message = "Synthetic detail", CreatedAt = when };

    private sealed class User : ICurrentUserService { public int UserId => 1; }
}
