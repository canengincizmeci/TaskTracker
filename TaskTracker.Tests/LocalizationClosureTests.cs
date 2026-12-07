using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using Xunit;

namespace TaskTracker.Tests;

public sealed class LocalizationClosureTests
{
    [Theory]
    [InlineData("tr", "Ana görev, alt görev değişikliklerine kapalı.")]
    [InlineData("en", "The parent task is locked for subtask changes.")]
    public void LocalizesKnownApiTextAndPreservesUnknownText(string language, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(expected, ApiMessageLocalization.Text("The parent task is locked for subtask changes."));
            Assert.Equal("User-entered task text", ApiMessageLocalization.Text("User-entered task text"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("en", "'İş teslimi.pdf' exceeds the configured file size limit.", "Attach at most 7 files per submission.")]
    [InlineData("tr", "'İş teslimi.pdf' dosyası belirlenen boyut sınırını aşıyor.", "Teslim başına en fazla 7 dosya ekleyin.")]
    public void LocalizesAttachmentErrorsWithoutChangingTheUserFileName(string language, string size, string count)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(size, AttachmentMessages.TooLarge("İş teslimi.pdf"));
            Assert.Equal(count, AttachmentMessages.SubmissionFileLimit(7));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [PostgreSqlFact]
    public async Task MigrationPreservesHistoricalNotificationsAndStructuredDeliveryStaysRecipientScoped()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync("20261205190502_AddNotificationTemplates");
        await using var db = database.CreateContext();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Notifications" ("UserId", "Type", "Title", "Message", "Activity")
            VALUES (1, 0, 'Historical title', 'Historical body', TRUE)
            """);
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Users" SET "PreferredLanguage" = 'tr' WHERE "Id" = 1""");
        await db.Database.MigrateAsync();

        var realtime = new RecordingRealtime();
        var owner = new NotificationManager(new UnitOfWork(db), new CurrentUser(1), realtime, NullLogger<NotificationManager>.Instance);
        var other = new NotificationManager(new UnitOfWork(db), new CurrentUser(2), realtime, NullLogger<NotificationManager>.Instance);
        await owner.CreateTemplatedTaskNotificationAsync(1, NotificationType.TaskUpdated, "Submission approved",
            "Revision 2 was approved.", 17, "task_approved_v1", "İş", 2);

        var rows = (await owner.GetNotificationsForUserAsync(1)).Data;
        var historical = Assert.Single(rows, item => item.TemplateKey is null);
        Assert.Equal("Historical body", historical.Message);
        Assert.Null(historical.TemplateRevision);
        var structured = Assert.Single(rows, item => item.TemplateKey == "task_approved_v1");
        Assert.Equal("İş", structured.TemplateTaskTitle);
        Assert.Equal(2, structured.TemplateRevision);
        Assert.Equal(1, realtime.Recipient);
        Assert.Equal(structured.TemplateRevision, realtime.Dto?.TemplateRevision);
        Assert.Empty((await other.GetNotificationsForUserAsync(2)).Data);
        Assert.False((await other.MarkAsReadAsync(structured.Id)).Success);
        Assert.True((await owner.MarkAsReadAsync(structured.Id)).Success);
        Assert.Equal("tr", await db.Users.Where(user => user.Id == 1).Select(user => user.PreferredLanguage).SingleAsync());
    }

    private sealed class CurrentUser(int id) : ICurrentUserService
    {
        public int UserId => id;
    }

    private sealed class RecordingRealtime : IRealtimeNotificationService
    {
        public int Recipient { get; private set; }
        public NotificationDto? Dto { get; private set; }

        public Task SendNotificationAsync(int userId, NotificationDto dto)
        {
            Recipient = userId;
            Dto = dto;
            return Task.CompletedTask;
        }
    }
}
