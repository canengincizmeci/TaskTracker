using System.Diagnostics;
using System.Text.Json;
using RabbitMQ.Client.Events;
using TaskTracker.Core.Messaging;
using TaskTracker.Messaging;

namespace TaskTracker.Messaging.Worker;

public sealed class TaskInvitationEmailConsumerService(RabbitMqOptions rabbit, IServiceScopeFactory scopes,
    MessagingMetrics metrics, ILogger<TaskInvitationEmailConsumerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ConsumeAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Invitation consumer session ended ({ErrorType})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task ConsumeAsync(CancellationToken ct)
    {
        await using var session = await RabbitMqSession.OpenAsync(rabbit, publisher: false, ct);
        var channel = session.Channel;
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) => { disconnected.TrySetResult(); return Task.CompletedTask; };
        await channel.BasicQosAsync(0, 1, global: false, ct);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.UnregisteredAsync += (_, _) => { disconnected.TrySetResult(); return Task.CompletedTask; };
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                var message = Decode(delivery, out var attempt);
                var disposition = InvitationDisposition.DeadLetter;
                if (message is not null)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var processor = scope.ServiceProvider.GetRequiredService<InvitationEmailDelivery>();
                    disposition = await processor.ProcessAsync(message, attempt, ct);
                }
                if (disposition == InvitationDisposition.Ack)
                    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
                else
                {
                    logger.LogWarning("Dead-lettering invitation event {EventId}", message?.EventId);
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
                    metrics.DeadLetters.Add(1);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Leave the delivery unsettled. Closing this channel redelivers it after
                // the reconnect delay; the quorum queue bounds these failures.
                logger.LogWarning("Invitation processing interrupted ({ErrorType})", ex.GetType().Name);
                disconnected.TrySetResult();
            }
            finally { metrics.ProcessingDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
        };
        await channel.BasicConsumeAsync(RabbitMqTopology.Queue, autoAck: false, consumerTag: "",
            noLocal: false, exclusive: false, arguments: null, consumer, ct);
        metrics.SetConsumerReady(true);
        try { await disconnected.Task.WaitAsync(ct); }
        finally { metrics.SetConsumerReady(false); }
    }

    private static TaskInvitationEmailRequestedV1? Decode(BasicDeliverEventArgs delivery, out int attempt)
    {
        attempt = 0;
        var properties = delivery.BasicProperties;
        if (delivery.Body.Length is 0 or > 4096 ||
            delivery.RoutingKey != TaskInvitationEmailRequestedV1.RoutingKey ||
            properties.ContentType != "application/json" || properties.Type != TaskInvitationEmailRequestedV1.RoutingKey ||
            properties.Headers is null ||
            !properties.Headers.TryGetValue(RabbitMqPublisher.AttemptHeader, out var raw) || raw is not int generation ||
            generation < 0)
            return null;
        attempt = generation;
        try
        {
            var item = JsonSerializer.Deserialize<TaskInvitationEmailRequestedV1>(delivery.Body.Span, RabbitMqPublisher.Json);
            return item is { InvitationId: > 0, TaskId: > 0, InvitedUserId: > 0 } &&
                item.EventId != Guid.Empty && item.EventId.ToString("D") == properties.MessageId &&
                item.EventType == TaskInvitationEmailRequestedV1.RoutingKey &&
                item.SchemaVersion == TaskInvitationEmailRequestedV1.Version &&
                item.OccurredAtUtc.Kind == DateTimeKind.Utc ? item : null;
        }
        catch (JsonException) { return null; }
    }
}
