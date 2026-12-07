using Microsoft.Extensions.Options;
using TaskTracker.Bussiness.Abstract;

namespace TaskTracker.API.Services;

public sealed class PersonalDataExportBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<PersonalDataExportOptions> options,
    ILogger<PersonalDataExportBackgroundService> logger) : BackgroundService
{
    private readonly PersonalDataExportOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.ProcessingEnabled)
            return;

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds));
        var lastSweep = DateTime.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<IPersonalDataExportProcessor>();

                while (!stoppingToken.IsCancellationRequested &&
                       await processor.ProcessNextAsync(stoppingToken))
                {
                }

                if (DateTime.UtcNow - lastSweep >= TimeSpan.FromMinutes(1))
                {
                    await processor.ExpireReadyArchivesAsync(stoppingToken);
                    lastSweep = DateTime.UtcNow;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Personal data export background loop encountered an error.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
