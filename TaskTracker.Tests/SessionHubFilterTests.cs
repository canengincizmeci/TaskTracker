using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskTracker.API.Services;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Utilities.Security.Jwt;

namespace TaskTracker.Tests;

public class SessionHubFilterTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Periodic_checks_disconnect_revoked_sessions_and_dispose_each_validation_scope()
    {
        await using var fixture = new Fixture();
        var active = await fixture.ConnectAsync(1);
        var revoked = await fixture.ConnectAsync(2);
        await using (var db = fixture.Database.CreateContext())
        {
            var token = await db.RefreshTokens.SingleAsync(x => x.UserId == 2);
            token.IsRevoked = true;
            await db.SaveChangesAsync();
        }

        var timer = await fixture.StartAsync();
        var scope = fixture.NextScope();
        timer.Tick();
        var first = await scope.WaitAsync(Deadline);
        await first.Disposed.Task.WaitAsync(Deadline);
        await revoked.Aborted.Task.WaitAsync(Deadline);
        Assert.False(active.Aborted.Task.IsCompleted);
        Assert.Throws<ObjectDisposedException>(() => first.Context!.ChangeTracker);
        Assert.Equal(1, fixture.Commands.Reads);
        Assert.Empty(fixture.Log.Entries);

        await fixture.RemoveAsync(revoked);
        scope = fixture.NextScope();
        timer.Tick();
        var second = await scope.WaitAsync(Deadline);
        await second.Disposed.Task.WaitAsync(Deadline);
        Assert.NotSame(first.Context, second.Context);
        Assert.Equal(2, fixture.Commands.Reads);
        Assert.False(active.Aborted.Task.IsCompleted);
    }

    [Fact]
    public async Task Stopping_while_waiting_for_a_tick_completes_without_an_error()
    {
        await using var fixture = new Fixture();
        var timer = await fixture.StartAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), timer.Period);
        await fixture.StopAsync();

        Assert.True(timer.Disposed);
        Assert.True(fixture.Filter.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(0, fixture.Commands.Reads);
        Assert.Empty(fixture.Log.Entries);
    }

    [Fact]
    public async Task Stopping_during_validation_cancels_the_query_and_disposes_its_scope()
    {
        await using var fixture = new Fixture();
        var caller = await fixture.ConnectAsync(1);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Commands.BeforeRead = async token =>
        {
            entered.TrySetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };

        var timer = await fixture.StartAsync();
        var scope = fixture.NextScope();
        timer.Tick();
        var token = await entered.Task.WaitAsync(Deadline);
        Assert.False(token.IsCancellationRequested);
        await fixture.StopAsync();

        var validationScope = await scope.WaitAsync(Deadline);
        Assert.True(token.IsCancellationRequested);
        Assert.True(validationScope.Disposed.Task.IsCompletedSuccessfully);
        Assert.Throws<ObjectDisposedException>(() => validationScope.Context!.ChangeTracker);
        Assert.True(timer.Disposed);
        Assert.True(fixture.Filter.ExecuteTask!.IsCompletedSuccessfully);
        Assert.False(caller.Aborted.Task.IsCompleted);
        Assert.Empty(fixture.Log.Entries);
    }

    [Fact]
    public async Task Database_failure_is_logged_and_fails_closed_then_the_next_tick_can_validate()
    {
        await using var fixture = new Fixture();
        var affected = await fixture.ConnectAsync(1);
        var failure = new DatabaseFailure();
        fixture.Commands.BeforeRead = _ => Task.FromException(failure);
        var timer = await fixture.StartAsync();
        var scope = fixture.NextScope();
        timer.Tick();

        await affected.Aborted.Task.WaitAsync(Deadline);
        Assert.True((await scope.WaitAsync(Deadline)).Disposed.Task.IsCompletedSuccessfully);
        var warning = Assert.Single(fixture.Log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Same(failure, warning.Exception);
        Assert.False(fixture.Filter.ExecuteTask!.IsCompleted);

        fixture.Commands.BeforeRead = null;
        await fixture.RemoveAsync(affected);
        var healthy = await fixture.ConnectAsync(2);
        scope = fixture.NextScope();
        timer.Tick();
        await (await scope.WaitAsync(Deadline)).Disposed.Task.WaitAsync(Deadline);
        Assert.False(healthy.Aborted.Task.IsCompleted);
    }

    [Fact]
    public async Task Unexpected_cancellation_is_not_treated_as_a_graceful_stop()
    {
        await using var fixture = new Fixture();
        await fixture.ConnectAsync(1);
        var timer = await fixture.StartAsync();
        using var unrelated = new CancellationTokenSource();
        unrelated.Cancel();
        fixture.Commands.BeforeRead = _ => Task.FromCanceled(unrelated.Token);
        var scope = fixture.NextScope();
        timer.Tick();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Filter.ExecuteTask!.WaitAsync(Deadline));
        Assert.Equal(unrelated.Token, error.CancellationToken);
        Assert.True((await scope.WaitAsync(Deadline)).Disposed.Task.IsCompletedSuccessfully);
        Assert.True(timer.Disposed);
    }

    [Fact]
    public async Task Unexpected_background_failure_is_logged_and_stops_the_host()
    {
        await using var fixture = new Fixture();
        await fixture.ConnectAsync(1);
        var failure = new InvalidOperationException("Unexpected validation failure.");
        fixture.Commands.BeforeRead = _ => Task.FromException(failure);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LogProvider(fixture.Log));
        builder.Services.AddSingleton<IHostedService>(fixture.Filter);
        using var host = builder.Build();
        await host.StartAsync();
        var stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stopping.Register(() => stopped.TrySetResult());

        var timer = await fixture.Clock.Ready.Task.WaitAsync(Deadline);
        timer.Tick();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Filter.ExecuteTask!.WaitAsync(Deadline));

        await stopped.Task.WaitAsync(Deadline);
        await host.StopAsync().WaitAsync(Deadline);
        Assert.Same(failure, error);
        Assert.Contains(fixture.Log.Entries, entry => entry.Level >= LogLevel.Error && entry.Exception == failure);
        Assert.True(timer.Disposed);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public TestDatabase Database { get; } = new();
        public ValidationCommands Commands { get; } = new();
        public ManualClock Clock { get; } = new();
        public RecordingLog Log { get; } = new();
        public SessionHubFilter Filter { get; }
        private readonly ServiceProvider provider;
        private TaskCompletionSource<ScopeProbe>? nextScope;

        public Fixture()
        {
            provider = new ServiceCollection().AddScoped<ScopeProbe>().AddScoped(services =>
            {
                var probe = services.GetRequiredService<ScopeProbe>();
                probe.Context = Database.CreateContext(Commands);
                Interlocked.Exchange(ref nextScope, null)?.TrySetResult(probe);
                return probe.Context;
            }).BuildServiceProvider();
            Filter = new(provider.GetRequiredService<IServiceScopeFactory>(), Log, Clock);
        }

        public Task<ScopeProbe> NextScope()
        {
            var upcoming = new TaskCompletionSource<ScopeProbe>(TaskCreationOptions.RunContinuationsAsynchronously);
            nextScope = upcoming;
            return upcoming.Task;
        }

        public async Task<Caller> ConnectAsync(int userId)
        {
            var sessionId = Guid.NewGuid();
            await using var db = Database.CreateContext();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.IsVerified = true;
            db.RefreshTokens.Add(new()
            {
                UserId = userId, SessionId = sessionId, Expires = DateTime.UtcNow.AddHours(1),
                TokenDigest = Convert.ToHexString(Guid.NewGuid().ToByteArray())
            });
            await db.SaveChangesAsync();
            var caller = new Caller(userId, sessionId);
            var connected = false;
            await Filter.OnConnectedAsync(new(caller, provider, new TestHub()), _ =>
            {
                connected = true;
                return Task.CompletedTask;
            });
            Assert.True(connected);
            Commands.ResetReads();
            return caller;
        }

        public Task RemoveAsync(Caller caller) =>
            Filter.OnDisconnectedAsync(new(caller, provider, new TestHub()), null, (_, _) => Task.CompletedTask);

        public async Task<ManualTimer> StartAsync()
        {
            await Filter.StartAsync(CancellationToken.None);
            return await Clock.Ready.Task.WaitAsync(Deadline);
        }

        public async Task StopAsync()
        {
            using var timeout = new CancellationTokenSource(Deadline);
            await Filter.StopAsync(timeout.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            Filter.Dispose();
            await provider.DisposeAsync();
            Database.Dispose();
        }
    }

    private sealed class ScopeProbe : IAsyncDisposable
    {
        public TaskTrackerDbContext? Context { get; set; }
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask DisposeAsync()
        {
            Disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ValidationCommands : DbCommandInterceptor
    {
        private int reads;
        public int Reads => Volatile.Read(ref reads);
        public Func<CancellationToken, Task>? BeforeRead { get; set; }
        public void ResetReads() => Interlocked.Exchange(ref reads, 0);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref reads);
            if (BeforeRead is { } beforeRead)
                await beforeRead(cancellationToken);
            return result;
        }
    }

    private sealed class DatabaseFailure() : DbException("Synthetic database error.");
    private sealed class TestHub : Hub;

    private sealed class Caller(int userId, Guid sessionId) : HubCallerContext
    {
        public TaskCompletionSource Aborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override string ConnectionId { get; } = Guid.NewGuid().ToString();
        public override string? UserIdentifier => userId.ToString();
        public override ClaimsPrincipal User { get; } = new(new ClaimsIdentity([
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(JwtHelper.SessionIdClaim, sessionId.ToString()), new(JwtHelper.SessionVersionClaim, "0")
        ]));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted.TrySetResult();
    }

    private sealed class ManualClock : TimeProvider
    {
        public TaskCompletionSource<ManualTimer> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(period, dueTime);
            var timer = new ManualTimer(callback, state, period);
            Ready.SetResult(timer);
            return timer;
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan period) : ITimer
    {
        public TimeSpan Period { get; } = period;
        public bool Disposed { get; private set; }
        public void Tick() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan nextPeriod) => throw new NotSupportedException();
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingLog : ILogger<SessionHubFilter>
    {
        public ConcurrentQueue<(LogLevel Level, Exception? Exception)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) Entries.Enqueue((level, error));
        }
    }

    private sealed class LogProvider(RecordingLog log) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => log;
        public void Dispose() { }
    }
}

