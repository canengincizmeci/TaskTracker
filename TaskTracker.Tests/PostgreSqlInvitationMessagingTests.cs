using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using RabbitMQ.Client;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Messaging;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Messaging;
using TaskTracker.Messaging.Worker;

namespace TaskTracker.Tests;

public class PostgreSqlInvitationMessagingTests
{
    [PostgreSqlFact]
    public async Task Invitation_activity_and_outbox_commit_and_roll_back_together()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AddTaskAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Test outbox write failure'; END $$;
            CREATE TRIGGER reject_test_outbox BEFORE INSERT ON "BusinessOutboxMessages"
              FOR EACH ROW EXECUTE FUNCTION reject_test_outbox();
            """);
        Assert.False(await InviteAsync(db, 2));
        Assert.Empty(await db.TaskShareInvitations.ToArrayAsync());
        Assert.Empty(await db.TaskActivities.ToArrayAsync());
        Assert.Empty(await db.BusinessOutboxMessages.ToArrayAsync());
        await db.Database.ExecuteSqlRawAsync("""DROP TRIGGER reject_test_outbox ON "BusinessOutboxMessages" """);

        // The API's domain path has no broker connection, including when none is running.
        Assert.True(await InviteAsync(db, 2));
        var invite = await db.TaskShareInvitations.SingleAsync();
        Assert.Equal(invite.Id, (await db.TaskActivities.SingleAsync()).InvitationId);
        var item = await db.BusinessOutboxMessages.SingleAsync();
        Assert.Equal(invite.Id, item.InvitationId);
        Assert.Equal(2, item.InvitedUserId);
        Assert.NotEqual(Guid.Empty, item.EventId);
        Assert.Null(item.PublishedAtUtc);
    }

    [PostgreSqlFact]
    public async Task Publishers_have_one_lease_and_restart_can_reclaim_without_accepting_stale_confirmation()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AddTaskAsync(db);
        Assert.True(await InviteAsync(db, 2));
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        var store = new BusinessOutboxStore(source);
        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => store.ClaimAsync(default)));
        var first = Assert.Single(claims.OfType<OutboxClaim>());
        Assert.Null((await db.BusinessOutboxMessages.AsNoTracking().SingleAsync()).PublishedAtUtc);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "BusinessOutboxMessages" SET "LockedUntilUtc" = clock_timestamp() - interval '1 second'
            """);
        var afterRestart = Assert.IsType<OutboxClaim>(await new BusinessOutboxStore(source).ClaimAsync(default));
        Assert.Equal(first.Message.EventId, afterRestart.Message.EventId);
        Assert.NotEqual(first.LeaseToken, afterRestart.LeaseToken);
        Assert.False(await store.SettleAsync(first, confirmed: true, default));
        Assert.True(await store.SettleAsync(afterRestart, confirmed: true, default));
        Assert.NotNull((await db.BusinessOutboxMessages.AsNoTracking().SingleAsync()).PublishedAtUtc);
    }

    [PostgreSqlFact]
    public async Task Development_dispatch_cutoff_leaves_old_outbox_rows_untouched()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AddTaskAsync(db);
        Assert.True(await InviteAsync(db, 2));
        Assert.True(await InviteAsync(db, 3));
        var rows = await db.BusinessOutboxMessages.AsNoTracking().OrderBy(item => item.InvitationId).ToArrayAsync();
        var options = new MessagingWorkerOptions { DevelopmentDispatchAfterInvitationId = rows[0].InvitationId };
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        var store = new BusinessOutboxStore(source, options);
        Assert.Equal(1L, (await store.BacklogAsync(default)).Count);
        var recent = Assert.IsType<OutboxClaim>(await store.ClaimAsync(default));
        Assert.Equal(rows[1].EventId, recent.Message.EventId);
        Assert.Null(await store.ClaimAsync(default));

        var mail = new FakeMail();
        using var metrics = new MessagingMetrics();
        var delivery = new InvitationEmailDelivery(db, mail, options, metrics,
            NullLogger<InvitationEmailDelivery>.Instance);
        Assert.Equal(InvitationDisposition.DeadLetter, await delivery.ProcessAsync(rows[0].Envelope(), 0, default));
        var held = await db.BusinessOutboxMessages.AsNoTracking().SingleAsync(item => item.EventId == rows[0].EventId);
        Assert.Equal(InvitationEmailDeliveryStatus.Pending, held.DeliveryStatus);
        Assert.Null(held.PublishedAtUtc);
        Assert.Equal(0, held.AttemptCount);
        Assert.Equal(0, mail.Calls);
    }

    [PostgreSqlFact]
    public async Task Explicit_quarantine_protects_only_named_invitations_during_recovery()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AddTaskAsync(db);
        Assert.True(await InviteAsync(db, 2));
        Assert.True(await InviteAsync(db, 3));
        var rows = await db.BusinessOutboxMessages.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync();
        var options = new MessagingWorkerOptions { DevelopmentQuarantinedInvitationIds = [rows[1].InvitationId] };
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        var store = new BusinessOutboxStore(source, options);
        Assert.Equal(1L, (await store.BacklogAsync(default)).Count);
        var claimed = Assert.IsType<OutboxClaim>(await store.ClaimAsync(default));
        Assert.Equal(rows[0].EventId, claimed.Message.EventId);
        Assert.True(await store.SettleAsync(claimed, confirmed: true, default));

        using var metrics = new MessagingMetrics();
        var mail = new FakeMail();
        async Task<InvitationDisposition> ConsumeAsync(TaskInvitationEmailRequestedV1 message)
        {
            await using var context = database.CreateContext();
            var delivery = new InvitationEmailDelivery(context, mail, options, metrics,
                NullLogger<InvitationEmailDelivery>.Instance);
            return await delivery.ProcessAsync(message, 0, default);
        }
        Assert.Equal(InvitationDisposition.DeadLetter, await ConsumeAsync(rows[1].Envelope()));
        Assert.Equal(0, mail.Calls);
        Assert.Equal(InvitationDisposition.Ack, await ConsumeAsync(claimed.Message));
        Assert.Equal(InvitationDisposition.Ack, await ConsumeAsync(claimed.Message));
        Assert.Equal(1, mail.Calls);
        Assert.Null(await store.ClaimAsync(default));
        var held = await db.BusinessOutboxMessages.AsNoTracking().SingleAsync(item => item.EventId == rows[1].EventId);
        Assert.Equal(InvitationEmailDeliveryStatus.Pending, held.DeliveryStatus);
        Assert.Null(held.PublishedAtUtc);
        Assert.Equal(0, held.AttemptCount);
    }

    [PostgreSqlFact]
    public async Task Consumer_serializes_duplicates_and_skips_cancelled_and_expired_invitations()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AddTaskAsync(db);
        Assert.True(await InviteAsync(db, 2));
        Assert.True(await InviteAsync(db, 3));
        db.TaskRequests.Add(TestDatabase.Task(2));
        await db.SaveChangesAsync();
        Assert.True(await InviteAsync(db, 2, task: 2));
        var cancelledId = await db.TaskShareInvitations.Where(i => i.TaskRequestId == 1 && i.InvitedUserId == 3)
            .Select(i => i.Id).SingleAsync();
        var version = await db.TaskRequests.Where(t => t.Id == 1).Select(t => t.Version).SingleAsync();
        Assert.True((await TaskCollaborationTestServices.TaskShares(db, 1).CancelInvitationAsync(cancelledId, version)).Success);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "TaskShareInvitations" SET "ExpiresAt" = clock_timestamp() - interval '1 second'
                WHERE "TaskRequestId" = 2;
            """);
        var rows = await db.BusinessOutboxMessages.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync();
        using var metrics = new MessagingMetrics();
        var mail = new FakeMail(delay: 150);
        async Task<InvitationDisposition> ConsumeAsync(BusinessOutboxMessage row)
        {
            await using var connection = database.CreateContext();
            return await new InvitationEmailDelivery(connection, mail, new(), metrics,
                NullLogger<InvitationEmailDelivery>.Instance).ProcessAsync(row.Envelope(), 0, default);
        }
        var decisions = await Task.WhenAll(ConsumeAsync(rows[0]), ConsumeAsync(rows[0]),
            ConsumeAsync(rows[1]), ConsumeAsync(rows[2]));
        Assert.All(decisions, d => Assert.Equal(InvitationDisposition.Ack, d));
        Assert.Equal(1, mail.Calls);
        Assert.Equal(new[] { InvitationEmailDeliveryStatus.Sent, InvitationEmailDeliveryStatus.Skipped,
            InvitationEmailDeliveryStatus.Skipped }, await db.BusinessOutboxMessages.AsNoTracking()
            .OrderBy(x => x.Id).Select(x => x.DeliveryStatus).ToArrayAsync());
    }

    [RabbitMessagingFact]
    public async Task Broker_recovery_confirm_consume_retry_and_dead_letter_work_end_to_end()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        await AddTaskAsync(db);
        Assert.True(await InviteAsync(db, 2));
        var rabbit = new RabbitMqOptions
        {
            Port = int.Parse(Environment.GetEnvironmentVariable("TASKTRACKER_TEST_RABBIT_PORT")!),
            Username = Environment.GetEnvironmentVariable("TASKTRACKER_TEST_RABBIT_USER")!,
            Password = Environment.GetEnvironmentVariable("TASKTRACKER_TEST_RABBIT_PASSWORD")!,
            VirtualHost = Environment.GetEnvironmentVariable("TASKTRACKER_TEST_RABBIT_VHOST") ?? "/"
        };
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        var store = new BusinessOutboxStore(source);
        using var metrics = new MessagingMetrics();
        var goodPort = rabbit.Port;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            rabbit.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        await using var publisher = new RabbitMqPublisher(rabbit);
        using var worker = new BusinessOutboxPublisherService(store, publisher, metrics,
            NullLogger<BusinessOutboxPublisherService>.Instance);
        Assert.True(await worker.PublishNextAsync(ct));
        Assert.Null((await db.BusinessOutboxMessages.AsNoTracking().SingleAsync(ct)).PublishedAtUtc);
        Assert.Null(await store.ClaimAsync(ct)); // Backoff prevents immediate retries.

        rabbit.Port = goodPort;
        await using var probe = await RabbitMqSession.OpenAsync(rabbit, publisher: true, ct);
        await Assert.ThrowsAsync<RabbitMQ.Client.Exceptions.PublishReturnException>(async () =>
            await probe.Channel.BasicPublishAsync(RabbitMqTopology.Exchange, "unbound.test", mandatory: true,
                new BasicProperties(), new byte[] { 0 }, ct));

        await ReadyAsync(db);
        Assert.True(await worker.PublishNextAsync(ct));
        Assert.NotNull((await db.BusinessOutboxMessages.AsNoTracking().SingleAsync(ct)).PublishedAtUtc);
        Assert.Equal(1u, (await probe.Channel.QueueDeclarePassiveAsync(RabbitMqTopology.Queue, ct)).MessageCount);

        var mail = new FakeMail(transientOnce: true);
        var services = new ServiceCollection();
        services.AddScoped(_ => database.CreateContext());
        services.AddSingleton(mail);
        services.AddSingleton<IInvitationMailTransport>(mail);
        services.AddSingleton(metrics);
        services.AddSingleton(new MessagingWorkerOptions());
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<InvitationEmailDelivery>>(NullLogger<InvitationEmailDelivery>.Instance);
        services.AddScoped<InvitationEmailDelivery>();
        await using var serviceProvider = services.BuildServiceProvider();
        using var consumer = new TaskInvitationEmailConsumerService(rabbit,
            serviceProvider.GetRequiredService<IServiceScopeFactory>(), metrics, NullLogger<TaskInvitationEmailConsumerService>.Instance);
        await consumer.StartAsync(ct);
        try
        {
            await WaitAsync(async () => await db.BusinessOutboxMessages.AsNoTracking().AnyAsync(x =>
                x.DeliveryAttempt == 1 && x.PublishedAtUtc == null, ct), ct);
            await ReadyAsync(db);
            Assert.True(await worker.PublishNextAsync(ct));
            await WaitAsync(async () => await db.BusinessOutboxMessages.AsNoTracking().AnyAsync(x =>
                x.DeliveryStatus == InvitationEmailDeliveryStatus.Sent, ct), ct);
            Assert.Equal(2, mail.Calls);
            var sent = await db.BusinessOutboxMessages.AsNoTracking().SingleAsync(ct);
            await publisher.PublishAsync(sent.Envelope(), sent.DeliveryAttempt, ct);

            Assert.True(await InviteAsync(db, 3));
            Assert.True(await worker.PublishNextAsync(ct));
            await WaitAsync(async () => (await probe.Channel.QueueDeclarePassiveAsync(RabbitMqTopology.DeadQueue, ct)).MessageCount > 0, ct);
            Assert.Equal(InvitationEmailDeliveryStatus.Dead, (await db.BusinessOutboxMessages.AsNoTracking()
                .SingleAsync(x => x.InvitedUserId == 3, ct)).DeliveryStatus);
            Assert.Equal(3, mail.Calls);
        }
        finally { await consumer.StopAsync(CancellationToken.None); }
    }

    private static async Task AddTaskAsync(TaskTrackerDbContext db)
    {
        db.TaskRequests.Add(TestDatabase.Task());
        await db.SaveChangesAsync();
    }

    private static async Task<bool> InviteAsync(TaskTrackerDbContext db, int user, int task = 1) =>
        (await TaskCollaborationTestServices.TaskShares(db, 1).InviteUserToTask(new()
        { TaskRequestId = task, Username = $"pg-user{user}", Permission = TaskPermission.Edit })).Success;

    private static Task ReadyAsync(TaskTrackerDbContext db) => db.Database.ExecuteSqlRawAsync("""
        UPDATE "BusinessOutboxMessages" SET "NextAttemptAtUtc" = clock_timestamp() - interval '1 second'
        WHERE "PublishedAtUtc" IS NULL
        """);

    private static async Task WaitAsync(Func<Task<bool>> ready, CancellationToken ct)
    {
        while (!await ready()) await Task.Delay(75, ct);
    }

    private sealed class FakeMail(int delay = 0, bool transientOnce = false) : IInvitationMailTransport
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public async Task SendAsync(string email, string title, string inviter, string url, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            Assert.EndsWith("@example.test", email);
            if (delay > 0) await Task.Delay(delay, ct);
            if (transientOnce && email == "pg-user3@example.test") throw new SmtpException(SmtpStatusCode.MailboxUnavailable);
            if (transientOnce && call == 1) throw new SmtpException(SmtpStatusCode.MailboxBusy);
        }
    }

    private sealed class RabbitMessagingFactAttribute : FactAttribute
    {
        public RabbitMessagingFactAttribute()
        {
            if (new[] { "TASKTRACKER_TEST_DATABASE", "TASKTRACKER_TEST_RABBIT_PORT",
                "TASKTRACKER_TEST_RABBIT_USER", "TASKTRACKER_TEST_RABBIT_PASSWORD" }
                .Any(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))))
                Skip = "Configure disposable PostgreSQL and RabbitMQ instances.";
        }
    }
}
