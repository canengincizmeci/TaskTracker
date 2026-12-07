using System.Text.Json;
using RabbitMQ.Client;
using TaskTracker.Core.Messaging;

namespace TaskTracker.Messaging;

public interface IOutboxPublisher
{
    Task PublishAsync(TaskInvitationEmailRequestedV1 message, int attempt, CancellationToken ct);
}

public sealed class RabbitMqPublisher(RabbitMqOptions options) : IOutboxPublisher, IAsyncDisposable
{
    public const string AttemptHeader = "tasktracker-attempt";
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
    private RabbitMqSession? session;

    // The outbox host calls this sequentially on one publisher channel.
    public async Task PublishAsync(TaskInvitationEmailRequestedV1 message, int attempt, CancellationToken ct)
    {
        try
        {
            session ??= await RabbitMqSession.OpenAsync(options, publisher: true, ct);
            var properties = new BasicProperties
            {
                MessageId = message.EventId.ToString("D"), Type = message.EventType,
                ContentType = "application/json", DeliveryMode = DeliveryModes.Persistent,
                Headers = new Dictionary<string, object?> { [AttemptHeader] = attempt }
            };
            // Confirmation tracking also faults on basic.return for mandatory unroutable messages.
            await session.Channel.BasicPublishAsync(RabbitMqTopology.Exchange, message.EventType, mandatory: true,
                properties, JsonSerializer.SerializeToUtf8Bytes(message, Json), ct);
        }
        catch
        {
            try { await DisposeAsync(); }
            catch (Exception) { /* Keep the original publish outcome for retry. */ }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        var previous = session;
        session = null;
        if (previous is not null) await previous.DisposeAsync();
    }
}
