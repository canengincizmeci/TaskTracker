using Microsoft.Extensions.Options;
using TaskTracker.Bussiness.Abstract;

namespace TaskTracker.API.Services;

public static class MlPredictionServiceExtensions
{
    public static IServiceCollection AddMlPredictionServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<MlPredictionOptions>(
            configuration.GetSection(MlPredictionOptions.SectionName));

        services.AddHttpClient<IMlPredictionClient, MlPredictionHttpClient>((sp, client) =>
        {
            var opts = sp.GetRequiredService<IOptions<MlPredictionOptions>>().Value;
            if (MlPredictionHttpClient.TryNormalizeBaseUri(opts.BaseUrl, out var baseUri))
            {
                client.BaseAddress = baseUri;
            }

            var timeoutSeconds = Math.Clamp(opts.TimeoutSeconds, 1, 60);
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        });

        return services;
    }
}
