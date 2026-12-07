using RabbitMQ.Client;
using TaskTracker.Messaging;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsRabbitSession(IConnection connection, IChannel channel) : IAsyncDisposable
{
    public IChannel Channel { get; } = channel;

    public static async Task<ProductAnalyticsRabbitSession> OpenAsync(
        RabbitMqOptions rabbit,
        ProductAnalyticsWorkerOptions workerOptions,
        bool publisher,
        CancellationToken ct)
    {
        var factory = new ConnectionFactory
        {
            HostName = rabbit.Host,
            Port = rabbit.Port,
            VirtualHost = rabbit.VirtualHost,
            UserName = rabbit.Username,
            Password = rabbit.Password,
            AutomaticRecoveryEnabled = false,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            ContinuationTimeout = TimeSpan.FromSeconds(8),
            RequestedHeartbeat = TimeSpan.FromSeconds(15),
            Ssl = new SslOption { Enabled = rabbit.UseTls, ServerName = rabbit.Host }
        };

        var connection = await factory.CreateConnectionAsync(
            publisher ? "tasktracker-pa-outbox" : "tasktracker-pa-consumer", ct);
        try
        {
            var channel = await connection.CreateChannelAsync(new CreateChannelOptions(publisher, publisher), ct);
            await DeclareTopologyAsync(channel, workerOptions, ct);
            return new ProductAnalyticsRabbitSession(connection, channel);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public static async Task DeclareTopologyAsync(
        IChannel channel,
        ProductAnalyticsWorkerOptions options,
        CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(options.Exchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(options.DeadLetterExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);

        await channel.QueueDeclareAsync(
            options.DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: ct);
        await channel.QueueBindAsync(options.DeadLetterQueue, options.DeadLetterExchange, options.RoutingKey, cancellationToken: ct);

        var args = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = options.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = options.RoutingKey,
            ["x-delivery-limit"] = 10
        };
        await channel.QueueDeclareAsync(
            options.Queue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: args,
            cancellationToken: ct);
        await channel.QueueBindAsync(options.Queue, options.Exchange, options.RoutingKey, cancellationToken: ct);
    }

    public async ValueTask DisposeAsync()
    {
        try { await Channel.DisposeAsync(); }
        finally { await connection.DisposeAsync(); }
    }
}
