using RabbitMQ.Client;
using TaskTracker.Core.Messaging;

namespace TaskTracker.Messaging;

public sealed class RabbitMqSession(IConnection connection, IChannel channel) : IAsyncDisposable
{
    public IChannel Channel { get; } = channel;

    public static async Task<RabbitMqSession> OpenAsync(RabbitMqOptions options, bool publisher, CancellationToken ct)
    {
        var factory = new ConnectionFactory
        {
            HostName = options.Host, Port = options.Port, VirtualHost = options.VirtualHost,
            UserName = options.Username, Password = options.Password,
            // The hosts reopen both the connection and channel after a failed session.
            AutomaticRecoveryEnabled = false,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            ContinuationTimeout = TimeSpan.FromSeconds(8),
            RequestedHeartbeat = TimeSpan.FromSeconds(15),
            Ssl = new SslOption { Enabled = options.UseTls, ServerName = options.Host }
        };
        var opened = await factory.CreateConnectionAsync(publisher ? "tasktracker-outbox" : "tasktracker-invitation", ct);
        try
        {
            var result = await opened.CreateChannelAsync(new CreateChannelOptions(publisher, publisher), ct);
            await RabbitMqTopology.DeclareAsync(result, ct);
            return new(opened, result);
        }
        catch
        {
            await opened.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await Channel.DisposeAsync(); }
        finally { await connection.DisposeAsync(); }
    }
}

public static class RabbitMqTopology
{
    public const string Exchange = "tasktracker.events";
    public const string Queue = "tasktracker.email.invitation.v1";
    public const string DeadExchange = "tasktracker.email.dead";
    public const string DeadQueue = "tasktracker.email.invitation.dlq";

    internal static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(DeadExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.QueueDeclareAsync(DeadQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: ct);
        await channel.QueueBindAsync(DeadQueue, DeadExchange, DeadQueue, cancellationToken: ct);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum", ["x-dead-letter-exchange"] = DeadExchange,
                ["x-dead-letter-routing-key"] = DeadQueue, ["x-dead-letter-strategy"] = "at-least-once",
                ["x-overflow"] = "reject-publish", ["x-delivery-limit"] = 20
            }, cancellationToken: ct);
        await channel.QueueBindAsync(Queue, Exchange, TaskInvitationEmailRequestedV1.RoutingKey, cancellationToken: ct);
    }
}
