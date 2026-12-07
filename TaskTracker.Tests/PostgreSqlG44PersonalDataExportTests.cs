using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskTracker.API.Controllers;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Tests;

public class PostgreSqlG44PersonalDataExportTests
{
    private sealed class StubWebHostEnvironment(string contentRootPath) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "TaskTracker.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = contentRootPath;
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StubCurrentUserService(int userId) : ICurrentUserService
    {
        public int UserId { get; } = userId;
        public string Role => "User";
    }

    private sealed class TempExportDir : IDisposable
    {
        public string RootPath { get; } = Path.Combine(
            Path.GetTempPath(),
            "TaskTrackerDsarTests",
            Guid.NewGuid().ToString("N"));

        public PrivatePersonalDataExportStore CreateStore(PersonalDataExportOptions? opts = null)
        {
            var options = opts ?? new PersonalDataExportOptions { RootPath = RootPath };
            return new PrivatePersonalDataExportStore(
                Options.Create(options),
                new StubWebHostEnvironment(RootPath));
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                    Directory.Delete(RootPath, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    [PostgreSqlFact]
    public async Task User_requests_processes_and_downloads_own_archive_without_ml_consent_and_excludes_secrets_and_third_party_pii()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        using var tempDir = new TempExportDir();

        // Ensure User 1 has NO ML consent granted, and User 2 posts third-party messages/reviews on a shared task.
        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "User1 DSAR Task",
            Description = "Personal task without ML consent",
            Category = "Governance",
            MlConsentGranted = false
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(t => t.Id).SingleAsync();

        db.TaskShares.Add(new TaskShare
        {
            TaskRequestId = taskId,
            SharedWithUserId = 2,
            Permission = TaskPermission.Edit,
            SharedAt = DateTime.UtcNow
        });
        db.TaskMessages.AddRange(
            new TaskMessage { TaskRequestId = taskId, SenderUserId = 1, Content = "USER1_OWN_MESSAGE", CreatedAt = DateTime.UtcNow },
            new TaskMessage { TaskRequestId = taskId, SenderUserId = 2, Content = "USER2_SECRET_THIRD_PARTY_CONTENT", CreatedAt = DateTime.UtcNow });
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = 1,
            SessionId = Guid.NewGuid(),
            TokenDigest = "RAW_REFRESH_DIGEST_MUST_NEVER_EXPORT",
            Expires = DateTime.UtcNow.AddDays(7)
        });
        await db.SaveChangesAsync();

        var options = Options.Create(new PersonalDataExportOptions { RootPath = tempDir.RootPath });
        var store = tempDir.CreateStore(options.Value);
        var manager = new PersonalDataExportManager(db, store, options);
        var processor = new PersonalDataExportProcessor(db, store, options, NullLogger<PersonalDataExportProcessor>.Instance);

        var created = await manager.CreateRequestAsync(1);
        Assert.True(created.Success);
        Assert.Equal(PersonalDataExportRequest.StatusPending, created.Data.Status);

        Assert.True(await processor.ProcessNextAsync());
        Assert.False(await processor.ProcessNextAsync());

        var ready = await manager.GetRequestAsync(1, created.Data.Id);
        Assert.True(ready.Success);
        Assert.Equal(PersonalDataExportRequest.StatusReady, ready.Data.Status);
        Assert.True(ready.Data.CanDownload);
        Assert.NotNull(ready.Data.ArchiveSha256);

        var download = await manager.AuthorizeDownloadAsync(1, created.Data.Id);
        Assert.True(download.Success);
        await using var ms = new MemoryStream();
        await using (download.Data.Content)
        {
            await download.Data.Content.CopyToAsync(ms);
        }

        var zipBytes = ms.ToArray();
        Assert.Equal(ready.Data.ArchiveSha256, Convert.ToHexStringLower(SHA256.HashData(zipBytes)));

        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var entryNames = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("manifest.json", entryNames);
        Assert.Contains("profile.json", entryNames);
        Assert.Contains("discussions.json", entryNames);
        Assert.Contains("consent-history.json", entryNames);

        var allText = new StringBuilder();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            allText.AppendLine(await reader.ReadToEndAsync());
        }

        var combined = allText.ToString();
        Assert.Contains("USER1_OWN_MESSAGE", combined);
        Assert.DoesNotContain("USER2_SECRET_THIRD_PARTY_CONTENT", combined);
        Assert.DoesNotContain("RAW_REFRESH_DIGEST_MUST_NEVER_EXPORT", combined);
        Assert.DoesNotContain("passwordHash", combined, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwordSalt", combined, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("storageKey", combined, StringComparison.OrdinalIgnoreCase);

        var manifestEntry = zip.GetEntry("manifest.json")!;
        using var mReader = new StreamReader(manifestEntry.Open(), Encoding.UTF8);
        using var manifestDoc = JsonDocument.Parse(await mReader.ReadToEndAsync());
        Assert.Equal(PersonalDataExportRequest.CurrentSchemaVersion, manifestDoc.RootElement.GetProperty("schemaVersion").GetString());
        Assert.False(manifestDoc.RootElement.GetProperty("mlConsentRequired").GetBoolean());
    }

    [PostgreSqlFact]
    public async Task Cross_user_and_admin_download_and_inspect_are_denied_and_audited()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        using var tempDir = new TempExportDir();

        // Promote User 2 to Admin role to prove Admin cannot read/download User 1's archive.
        var adminClaim = await db.OperationClaims.FirstOrDefaultAsync(c => c.Name == "Admin")
            ?? db.OperationClaims.Add(new OperationClaim { Name = "Admin" }).Entity;
        await db.SaveChangesAsync();
        db.UserOperationClaims.Add(new UserOperationClaim { UserId = 2, OperationClaimId = adminClaim.Id });
        await db.SaveChangesAsync();

        var options = Options.Create(new PersonalDataExportOptions { RootPath = tempDir.RootPath });
        var store = tempDir.CreateStore(options.Value);
        var manager = new PersonalDataExportManager(db, store, options);
        var processor = new PersonalDataExportProcessor(db, store, options, NullLogger<PersonalDataExportProcessor>.Instance);

        var created = await manager.CreateRequestAsync(1);
        Assert.True(await processor.ProcessNextAsync());

        // User 2 (even with Admin role) cannot inspect or download User 1's request.
        var getAsUser2 = await manager.GetRequestAsync(2, created.Data.Id);
        Assert.False(getAsUser2.Success);

        var downloadAsAdmin = await manager.AuthorizeDownloadAsync(2, created.Data.Id);
        Assert.False(downloadAsAdmin.Success);

        var deniedAudit = await db.PersonalDataExportAuditEvents
            .SingleAsync(e => e.ExportRequestId == created.Data.Id && e.EventType == PersonalDataExportAuditEvent.EventDownloadDenied);
        Assert.Equal(2, deniedAudit.ActorUserId);
        Assert.Equal("not_owner", deniedAudit.DetailCode);
    }

    [PostgreSqlFact]
    public async Task Quota_idempotency_cancellation_expiration_and_failed_cleanup_are_enforced()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        using var tempDir = new TempExportDir();

        var options = Options.Create(new PersonalDataExportOptions
        {
            RootPath = tempDir.RootPath,
            MaxRequestsPer24Hours = 2,
            ArchiveLifetimeHours = 24
        });
        var store = tempDir.CreateStore(options.Value);
        var manager = new PersonalDataExportManager(db, store, options);
        var processor = new PersonalDataExportProcessor(db, store, options, NullLogger<PersonalDataExportProcessor>.Instance);

        // Concurrent/duplicate creation returns the single active Pending request idempotently.
        var req1 = await manager.CreateRequestAsync(1);
        var req1Dup = await manager.CreateRequestAsync(1);
        Assert.True(req1.Success);
        Assert.True(req1Dup.Success);
        Assert.Equal(req1.Data.Id, req1Dup.Data.Id);

        // Cancel Pending request, then create a second one and process it.
        var cancelled = await manager.CancelRequestAsync(1, req1.Data.Id);
        Assert.True(cancelled.Success);
        Assert.Equal(PersonalDataExportRequest.StatusCancelled, cancelled.Data.Status);

        var req2 = await manager.CreateRequestAsync(1);
        Assert.True(req2.Success);
        Assert.True(await processor.ProcessNextAsync());

        // 3rd request within 24h hits quota (MaxRequestsPer24Hours = 2).
        var req3 = await manager.CreateRequestAsync(1);
        Assert.False(req3.Success);
        Assert.Equal(PersonalDataExportManager.ExportQuotaExceededMessage, req3.Message);

        // Expire req2 manually and verify download is rejected and physical file is removed.
        var entity2 = await db.PersonalDataExportRequests.SingleAsync(x => x.Id == req2.Data.Id);
        var key = entity2.StorageKey!;
        Assert.True(store.Exists(key));
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"PersonalDataExportRequests\" SET \"ExpiresAtUtc\" = {0} WHERE \"Id\" = {1}",
            DateTime.UtcNow.AddMinutes(-5),
            entity2.Id);
        db.Entry(entity2).State = EntityState.Detached;

        var expiredDownload = await manager.AuthorizeDownloadAsync(1, entity2.Id);
        Assert.False(expiredDownload.Success);
        Assert.Equal(PersonalDataExportManager.ExportExpiredMessage, expiredDownload.Message);
        Assert.False(store.Exists(key));

        // Path traversal attempts fail closed.
        Assert.Throws<InvalidOperationException>(() => store.Resolve("../escape"));
        Assert.Throws<InvalidOperationException>(() => store.Resolve("not-32-hex"));

        // Failed archive write cleans up temporary .tmp files.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveAsync(async (stream, _) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 });
                throw new InvalidOperationException("Simulated write failure");
            }, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(tempDir.RootPath, "*.tmp"));
    }

    [PostgreSqlFact]
    public async Task Audit_events_are_append_only_and_migration_roundtrip_succeeds()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        using var tempDir = new TempExportDir();

        var options = Options.Create(new PersonalDataExportOptions { RootPath = tempDir.RootPath });
        var manager = new PersonalDataExportManager(db, tempDir.CreateStore(options.Value), options);
        var req = await manager.CreateRequestAsync(1);
        Assert.True(req.Success);

        var audit = await db.PersonalDataExportAuditEvents.SingleAsync(a => a.ExportRequestId == req.Data.Id);
        db.PersonalDataExportAuditEvents.Remove(audit);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.Entry(audit).State = EntityState.Unchanged;

        var updateEx = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync(
                "UPDATE \"PersonalDataExportAuditEvents\" SET \"DetailCode\" = 'tampered' WHERE \"Id\" = {0}",
                audit.Id));
        Assert.Equal("55000", updateEx.SqlState);

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261206150827_AddPhaseG43PolicyAcknowledgments");

        var tableCountAfterDown = await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'PersonalDataExportRequests'")
            .SingleAsync();
        Assert.Equal(0, tableCountAfterDown);

        await migrator.MigrateAsync();

        var tableCountAfterUp = await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'PersonalDataExportRequests'")
            .SingleAsync();
        Assert.Equal(1, tableCountAfterUp);
    }
}
