using System.Globalization;
using System.Text.Json;

namespace TaskTracker.Analytics.Worker;

internal static class CreationDelayCommand
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        try
        {
            if (args.Length is < 5 or > 6)
                throw new ArgumentException("Usage: creation-delay build <user-id> <workspace-id|-> <task-id|-> <UTC-cutoff> or creation-delay read <user-id> <workspace-id|-> <task-id|->");

            var scope = new CreationDelayScope(int.Parse(args[2], NumberStyles.None, CultureInfo.InvariantCulture),
                ParseOptionalId(args[3]), ParseOptionalId(args[4]));
            await using var connections = new WorkerConnections(Required("ConnectionStrings__AnalyticsSource"),
                Required("ConnectionStrings__AnalyticsTarget"));
            var dataset = new CreationDelayDataset(connections, Convert.FromBase64String(Required("TASKTRACKER_DATASET_KEY")),
                Required("TASKTRACKER_DATASET_GIT_SHA"));
            object result;
            if (args[1] == "build" && args.Length == 6)
            {
                if (!DateTime.TryParseExact(args[5], ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var cutoff))
                    throw new ArgumentException("Use a UTC label cutoff ending in Z.");
                result = await dataset.BuildAsync(scope, cutoff, ct);
            }
            else if (args[1] == "read" && args.Length == 5)
            {
                var reference = await JsonSerializer.DeserializeAsync<CreationDelayReference>(
                    Console.OpenStandardInput(), CreationDelayJson.Options, ct)
                    ?? throw new ArgumentException("Provide the signed dataset reference on stdin.");
                result = await dataset.ReadAsync(reference, scope, ct);
            }
            else
            {
                throw new ArgumentException("Use the creation-delay build or read command with its required arguments.");
            }
            await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(), result, CreationDelayJson.Options, ct);
            Console.WriteLine();
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex is JsonException ? "The dataset reference is invalid JSON." : ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            Console.Error.WriteLine("The dataset databases could not be verified within the build deadline.");
            return 1;
        }
    }

    private static int? ParseOptionalId(string value) =>
        value == "-" ? null : int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string Required(string variable) =>
        Environment.GetEnvironmentVariable(variable) ?? throw new ArgumentException($"{variable} is required.");
}
