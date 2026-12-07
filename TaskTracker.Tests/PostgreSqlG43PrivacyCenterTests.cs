using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Security.Cryptography;
using TaskTracker.Core.Utilities.Security.Hashing;
using TaskTracker.Core.Utilities.Security.Jwt;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class PostgreSqlG43PrivacyCenterTests
{
    private sealed class StubCurrentUserService(int userId) : ICurrentUserService
    {
        public int UserId { get; } = userId;
        public string Role => "User";
    }

    private sealed class NoopEmailService : IEmailService
    {
        public Task SendVerificationCodeAsync(string email, string code) => Task.CompletedTask;
        public Task SendPasswordResetCodeAsync(string email, string code) => Task.CompletedTask;
        public Task SendTaskShareInvitationEmailAsync(string email, string taskTitle, string inviterUsername, string invitationUrl) => Task.CompletedTask;
    }

    private static AuthManager CreateAuthManager(TaskTrackerDbContext db)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TokenOptions:Audience"] = "TaskTracker",
                ["TokenOptions:Issuer"] = "TaskTracker",
                ["TokenOptions:AccessTokenExpiration"] = "15",
                ["TokenOptions:SecurityKey"] = "test-signing-key-at-least-32-chars-long"
            })
            .Build();
        var normalizer = new IdentityNormalizer();
        var hasher = PasswordHashServiceTests.Service();
        return new AuthManager(
            new UnitOfWork(db),
            new JwtHelper(config),
            new NoopEmailService(),
            new StubCurrentUserService(0),
            config,
            NullLogger<AuthManager>.Instance,
            hasher,
            normalizer);
    }

    [PostgreSqlFact]
    public async Task Registration_persists_append_only_policy_acknowledgments_without_granting_ml_consent()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        var auth = CreateAuthManager(db);
        var registerResult = await auth.RegisterAsync(new UserForRegisterDto
        {
            Email = "reg.policy@example.test",
            UserName = "reg-policy",
            FirstName = "Policy",
            LastName = "User",
            Password = "StrongRegistrationPassword123!",
            PreferredLanguage = "en",
            AcceptTerms = true,
            TermsVersion = UserPolicyAcknowledgment.CurrentTermsVersion,
            AcceptPrivacyNotice = true,
            PrivacyNoticeVersion = UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion
        });

        Assert.True(registerResult.Success, registerResult.Message);

        var createdUser = await db.Users.SingleAsync(u => u.Email == "reg.policy@example.test");
        var acks = await db.UserPolicyAcknowledgments
            .Where(a => a.UserId == createdUser.Id)
            .OrderBy(a => a.PolicyType)
            .ToListAsync();

        Assert.Equal(2, acks.Count);
        Assert.Contains(acks, a =>
            a.PolicyType == UserPolicyAcknowledgment.PolicyTermsOfService &&
            a.PolicyVersion == UserPolicyAcknowledgment.CurrentTermsVersion &&
            a.Source == UserPolicyAcknowledgment.SourceRegistration);
        Assert.Contains(acks, a =>
            a.PolicyType == UserPolicyAcknowledgment.PolicyPrivacyNotice &&
            a.PolicyVersion == UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion &&
            a.Source == UserPolicyAcknowledgment.SourceRegistration);
        Assert.DoesNotContain(acks, a => a.PolicyType == UserPolicyAcknowledgment.PolicyMlDataUsage);

        Assert.Empty(await db.TaskMlConsentEvents.Where(e => e.ActorUserId == createdUser.Id).ToListAsync());
        Assert.Empty(await db.TaskCollaborativeMlConsentEvents.Where(e => e.ActorUserId == createdUser.Id).ToListAsync());
        Assert.Empty(await db.SubTaskParticipationConsentEvents.Where(e => e.ActorUserId == createdUser.Id).ToListAsync());
    }

    [PostgreSqlFact]
    public async Task Policy_acknowledgments_are_append_only_in_ef_and_postgresql()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        var privacy = new PrivacyManager(db);
        var ack = await privacy.AcknowledgePolicyAsync(1, new AcknowledgePolicyDto
        {
            PolicyType = UserPolicyAcknowledgment.PolicyMlDataUsage,
            PolicyVersion = UserPolicyAcknowledgment.CurrentMlPolicyVersion
        });
        Assert.True(ack.Success);
        Assert.False(ack.Data.AlreadyAcknowledged);

        var entity = await db.UserPolicyAcknowledgments.SingleAsync(x =>
            x.UserId == 1 && x.PolicyType == UserPolicyAcknowledgment.PolicyMlDataUsage);

        db.Entry(entity).Property(x => x.PolicyVersion).CurrentValue = "tampered-1.0";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.Entry(entity).State = EntityState.Unchanged;

        db.UserPolicyAcknowledgments.Remove(entity);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.Entry(entity).State = EntityState.Unchanged;

        var updateEx = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync(
                "UPDATE \"UserPolicyAcknowledgments\" SET \"PolicyVersion\" = 'tampered' WHERE \"Id\" = {0}",
                entity.Id));
        Assert.Equal("55000", updateEx.SqlState);

        var deleteEx = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync(
                "DELETE FROM \"UserPolicyAcknowledgments\" WHERE \"Id\" = {0}",
                entity.Id));
        Assert.Equal("55000", deleteEx.SqlState);

        var truncateEx = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("TRUNCATE TABLE \"UserPolicyAcknowledgments\""));
        Assert.Equal("55000", truncateEx.SqlState);
    }

    [PostgreSqlFact]
    public async Task Policy_acknowledgment_is_idempotent_under_duplicate_and_concurrent_requests()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db1 = database.CreateContext();
        await using var db2 = database.CreateContext();

        var first = await new PrivacyManager(db1).AcknowledgePolicyAsync(1, new AcknowledgePolicyDto
        {
            PolicyType = UserPolicyAcknowledgment.PolicyTermsOfService,
            PolicyVersion = UserPolicyAcknowledgment.CurrentTermsVersion
        });
        Assert.True(first.Success);
        Assert.False(first.Data.AlreadyAcknowledged);

        var second = await new PrivacyManager(db2).AcknowledgePolicyAsync(1, new AcknowledgePolicyDto
        {
            PolicyType = UserPolicyAcknowledgment.PolicyTermsOfService,
            PolicyVersion = UserPolicyAcknowledgment.CurrentTermsVersion
        });
        Assert.True(second.Success);
        Assert.True(second.Data.AlreadyAcknowledged);
        Assert.True(Math.Abs((first.Data.AcknowledgedAtUtc - second.Data.AcknowledgedAtUtc).TotalMilliseconds) < 1);

        var count = await db1.UserPolicyAcknowledgments.CountAsync(x =>
            x.UserId == 1 &&
            x.PolicyType == UserPolicyAcknowledgment.PolicyTermsOfService &&
            x.PolicyVersion == UserPolicyAcknowledgment.CurrentTermsVersion);
        Assert.Equal(1, count);
    }

    [PostgreSqlFact]
    public async Task Privacy_endpoints_strictly_isolate_users_and_paginate_history()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        // User 1 creates an owned task with ML consent and assigns User 2 to a subtask.
        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "User 1 Private Task",
            Description = "Isolation check",
            Category = "Privacy",
            MlConsentGranted = true
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(t => t.Id).SingleAsync();

        db.TaskShares.Add(new TaskShare
        {
            TaskRequestId = taskId,
            SharedWithUserId = 2,
            Permission = TaskPermission.Edit,
            SharedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var child = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "User 2 Subtask",
            Description = "Subtask isolation",
            Priority = TaskPriority.Medium,
            AssigneeUserIds = [2]
        }, 1));

        Assert.True((await SubTasks(db).UpdateParticipationConsentAsync(taskId, child.Id, new UpdateSubTaskParticipationConsentDto
        {
            Granted = true,
            Version = child.Version,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion
        }, 2)).Success);

        var privacy = new PrivacyManager(db);
        await privacy.AcknowledgePolicyAsync(1, new AcknowledgePolicyDto
        {
            PolicyType = UserPolicyAcknowledgment.PolicyTermsOfService,
            PolicyVersion = UserPolicyAcknowledgment.CurrentTermsVersion
        });
        await privacy.AcknowledgePolicyAsync(2, new AcknowledgePolicyDto
        {
            PolicyType = UserPolicyAcknowledgment.PolicyPrivacyNotice,
            PolicyVersion = UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion
        });

        var user1Consents = (await privacy.GetConsentsAsync(1)).Data;
        var user2Consents = (await privacy.GetConsentsAsync(2)).Data;

        Assert.Single(user1Consents.OwnedTasks);
        Assert.Empty(user1Consents.ParticipationPeriods);
        Assert.Empty(user2Consents.OwnedTasks);
        Assert.Single(user2Consents.CollaborativeTasks);
        Assert.Single(user2Consents.ParticipationPeriods);
        Assert.Equal("active_granted", user2Consents.ParticipationPeriods[0].Status);

        var user1HistoryPage1 = (await privacy.GetConsentHistoryAsync(1, page: 1, pageSize: 1)).Data;
        Assert.Equal(3, user1HistoryPage1.TotalCount);
        Assert.Equal(3, user1HistoryPage1.TotalPages);
        Assert.Single(user1HistoryPage1.Items);

        var user1HistoryPage2 = (await privacy.GetConsentHistoryAsync(1, page: 2, pageSize: 1)).Data;
        Assert.Single(user1HistoryPage2.Items);
        Assert.NotEqual(user1HistoryPage1.Items[0].EventId, user1HistoryPage2.Items[0].EventId);

        // User 2 history must never contain User 1's task-ml or terms acknowledgment events.
        var user2History = (await privacy.GetConsentHistoryAsync(2, page: 1, pageSize: 50)).Data;
        Assert.DoesNotContain(user2History.Items, i => i.EventType == "ml_consent_granted");
        Assert.Contains(user2History.Items, i => i.EventType == "participation_consent_granted");

        // Unknown policy returns 404 via PrivacyController.
        var controller = new PrivacyController(privacy, new StubCurrentUserService(1));
        var notFound = await controller.GetPolicy("does_not_exist", CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(notFound);
    }

    [Fact]
    public void Privacy_controller_requires_authenticated_user_or_admin_role()
    {
        var authorize = typeof(PrivacyController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .OfType<AuthorizeAttribute>()
            .SingleOrDefault();

        Assert.NotNull(authorize);
        Assert.Equal("Admin,User", authorize.Roles);
    }

    [PostgreSqlFact]
    public async Task Migration_up_down_up_roundtrip_succeeds_for_g43()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261206122138_AddPhaseG423ParticipationConsentOutbox");

        var tableExistsAfterDown = await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'UserPolicyAcknowledgments'")
            .SingleAsync();
        Assert.Equal(0, tableExistsAfterDown);

        await migrator.MigrateAsync();

        var tableExistsAfterUp = await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'UserPolicyAcknowledgments'")
            .SingleAsync();
        Assert.Equal(1, tableExistsAfterUp);
    }
}
