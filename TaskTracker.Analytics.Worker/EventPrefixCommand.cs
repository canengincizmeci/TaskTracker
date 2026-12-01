using System.Globalization;
using System.Text.Json;

namespace TaskTracker.Analytics.Worker;

internal static class EventPrefixCommand
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        try
        {
            if (args.Length is < 5 or > 7)
                throw new ArgumentException("Use event-prefix capture <user-id> <task-id> <workspace-id|-> or event-prefix/process-projection/temporal-features read <user-id> <task-id> <workspace-id|-> <checkpoint-id> [UTC-prediction-time].");
            var scope = new KnowledgeScope(ParseId(args[2]), ParseId(args[3]), args[4] == "-" ? null : ParseId(args[4]));
            await using var connections = new WorkerConnections(Required("ConnectionStrings__AnalyticsSource"),
                Required("ConnectionStrings__AnalyticsTarget"));
            var store = new KnowledgeCheckpointStore(connections);
            object result;
            if (args[0] == "event-prefix" && args[1] == "capture" && args.Length == 5)
                result = await store.CaptureAsync(scope, ct);
            else if (args[1] == "read" && args.Length is 6 or 7)
            {
                var checkpointId = Guid.Parse(args[5]);
                DateTime? prediction = args.Length == 7 ? ParseUtc(args[6]) : null;
                result = args[0] switch
                {
                    "process-projection" => await new ProcessProjectionStore(store).ReadAsync(scope, checkpointId, prediction, ct),
                    "temporal-features" => await new TemporalFeatureStore(store).ReadAsync(scope, checkpointId, prediction, ct),
                    _ => await store.ReadAsync(scope, checkpointId, prediction, ct)
                };
            }
            else
                throw new ArgumentException("Provide the required capture or read arguments.");
            await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(), result, CreationDelayJson.Options, ct);
            Console.WriteLine();
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        catch (InvalidAnalyticsEventException)
        {
            Console.Error.WriteLine("The checkpoint contains unsupported or invalid event evidence.");
            return 1;
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            Console.Error.WriteLine("The checkpoint databases could not be verified.");
            return 1;
        }
    }

    private static int ParseId(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static DateTime ParseUtc(string value) =>
        DateTime.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var result)
            ? result : throw new ArgumentException("Provide a UTC prediction timestamp ending in Z.");

    private static string Required(string variable) =>
        Environment.GetEnvironmentVariable(variable) ?? throw new ArgumentException($"{variable} is required.");
}
