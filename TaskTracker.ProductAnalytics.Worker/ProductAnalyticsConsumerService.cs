using System.Text;
using System.Text.Json;
using RabbitMQ.Client.Events;
using TaskTracker.Messaging;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsConsumerService(
    RabbitMqOptions rabbit,
    ProductAnalyticsWorkerOptions options,
    ProductAnalyticsStore store,
    ProductAnalyticsMetrics metrics,
    ILogger<ProductAnalyticsConsumerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeLoopAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Product analytics consumer session ended ({ErrorType})", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ConsumeLoopAsync(CancellationToken ct)
    {
        await using var session = await ProductAnalyticsRabbitSession.OpenAsync(rabbit, options, publisher: false, ct);
        var channel = session.Channel;
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) => { disconnected.TrySetResult(); return Task.CompletedTask; };
        await channel.BasicQosAsync(0, (ushort)Math.Clamp(options.PrefetchCount, 1, 100), global: false, ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.UnregisteredAsync += (_, _) => { disconnected.TrySetResult(); return Task.CompletedTask; };
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                var json = Encoding.UTF8.GetString(delivery.Body.Span);
                var envelope = JsonSerializer.Deserialize<ProductAnalyticsEnvelope>(json);
                if (envelope is null)
                {
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
                    metrics.RecordDeadLettered();
                    return;
                }

                var inserted = await store.IngestAsync(envelope, ct);
                if (inserted)
                {
                    metrics.RecordIngested();
                    logger.LogInformation(
                        "Ingested product analytics event {EventId} ({Stream}/{EventType}) CorrelationId={CorrelationId}",
                        envelope.EventId, envelope.Stream, envelope.EventType, envelope.CorrelationId);
                }
                else
                {
                    metrics.RecordDeduplicated();
                    logger.LogInformation(
                        "Deduplicated product analytics event {EventId} ({Stream}/{EventType})",
                        envelope.EventId, envelope.Stream, envelope.EventType);
                }

                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                logger.LogWarning("Dead-lettering invalid product analytics event ({ErrorType})", ex.GetType().Name);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, ct);
                metrics.RecordDeadLettered();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Product analytics ingestion transient error ({ErrorType}); requeuing", ex.GetType().Name);
                metrics.RecordRetry();
                await Task.Delay(500, ct);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, ct);
            }
        };

        await channel.BasicConsumeAsync(
            options.Queue,
            autoAck: false,
            consumerTag: "",
            noLocal: false,
            exclusive: false,
            arguments: null,
            consumer: consumer,
            cancellationToken: ct);
        await using var reg = ct.Register(() => disconnected.TrySetResult());
        await disconnected.Task;
    }
}
