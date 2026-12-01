using System.Globalization;
using System.Text.Json;

namespace TaskTracker.Analytics.Worker;

internal static class DatasetLineageCommand
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        try
        {
            if (args.Length < 6)
            {
                return await WriteErrorAsync(null, null, null, null, "invalid_arguments",
                    "Usage: dataset-lineage build [dataset-contract] <user-id> <workspace-id|-> <task-id|-> <UTC-cutoff|-> [checkpoint-id|-] " +
                    "or dataset-lineage verify|read <user-id> <workspace-id|-> <task-id|-> <dataset-build-id|->", ct);
            }

            await using var connections = new WorkerConnections(
                Required("ConnectionStrings__AnalyticsSource"),
                Required("ConnectionStrings__AnalyticsTarget"));

            byte[] key;
            try { key = Convert.FromBase64String(Required("TASKTRACKER_DATASET_KEY")); }
            catch (FormatException) { throw new ArgumentException("TASKTRACKER_DATASET_KEY must be valid base64."); }

            var store = new DatasetLineageStore(connections, key, Required("TASKTRACKER_DATASET_GIT_SHA"));
            var subcommand = args[1];

            if (subcommand == "build")
            {
                var hasExplicitContract = !IsUnsignedInteger(args[2]);
                var contract = hasExplicitContract ? args[2] : CreationDelayLabels.Version;
                var offset = hasExplicitContract ? 3 : 2;
                var remaining = args.Length - offset;
                if (remaining is < 4 or > 5)
                    throw new ArgumentException("Provide <user-id> <workspace-id|-> <task-id|-> <UTC-cutoff|-> [checkpoint-id|-].");

                if (contract != CreationDelayLabels.Version)
                {
                    return await WriteErrorAsync(null, contract, null,
                        DatasetVerificationStatus.VersionUnsupported,
                        "unsupported_dataset_contract_version",
                        $"Dataset contract '{contract}' is not supported by this builder.", ct);
                }

                var scope = new CreationDelayScope(
                    ParsePositiveId(args[offset]),
                    ParseOptionalId(args[offset + 1]),
                    ParseOptionalId(args[offset + 2]));
                var cutoff = args[offset + 3] == "-" ? (DateTime?)null : ParseUtc(args[offset + 3]);
                var checkpointId = remaining == 5 && args[offset + 4] != "-"
                    ? Guid.Parse(args[offset + 4])
                    : (Guid?)null;

                var built = await store.BuildCreationDelayAsync(scope, cutoff, checkpointId, ct);
                await WriteJsonStdoutAsync(built, ct);
                return 0;
            }

            if (subcommand is "verify" or "read" && args.Length == 6)
            {
                var scope = new CreationDelayScope(
                    ParsePositiveId(args[2]),
                    ParseOptionalId(args[3]),
                    ParseOptionalId(args[4]));

                Guid? buildId = null;
                DatasetLineageEnvelope? envelope = null;
                if (args[5] == "-")
                {
                    try
                    {
                        envelope = await JsonSerializer.DeserializeAsync<DatasetLineageEnvelope>(
                            Console.OpenStandardInput(), CreationDelayJson.Options, ct)
                            ?? throw new JsonException("Empty lineage input.");
                    }
                    catch (JsonException)
                    {
                        if (subcommand == "verify")
                        {
                            var invalidJsonResult = new DatasetLineageVerificationResult(
                                LineageContract: DatasetLineageVersions.Contract,
                                LineageSchemaVersion: DatasetLineageVersions.SchemaVersion,
                                DatasetBuildId: null,
                                DatasetContractVersion: null,
                                KnowledgeCheckpointId: null,
                                DatasetContentHash: null,
                                RecomputedContentHash: null,
                                RowCount: null,
                                RecomputedRowCount: null,
                                VerificationStatus: DatasetVerificationStatus.Invalidated,
                                InvalidationReason: "manifest_tampered",
                                Checks: new(null, null, null, null, null, null, null, null, null, null));
                            await WriteJsonStdoutAsync(invalidJsonResult, ct);
                            return 1;
                        }
                        return await WriteErrorAsync(null, null, null,
                            DatasetVerificationStatus.Invalidated, "manifest_tampered",
                            "The dataset lineage envelope on stdin is invalid JSON.", ct);
                    }
                }
                else
                {
                    buildId = Guid.Parse(args[5]);
                }

                if (subcommand == "verify")
                {
                    var verification = await store.VerifyAsync(scope, buildId, envelope, ct);
                    await WriteJsonStdoutAsync(verification, ct);
                    return verification.IsVerified ? 0 : 1;
                }

                var readResult = await store.ReadCreationDelayAsync(scope, buildId, envelope, ct);
                await WriteJsonStdoutAsync(readResult, ct);
                return 0;
            }

            throw new ArgumentException("Unsupported dataset-lineage subcommand or argument count.");
        }
        catch (DatasetLineageException ex)
        {
            var v = ex.Verification;
            return await WriteErrorAsync(v.DatasetBuildId, v.DatasetContractVersion, v.KnowledgeCheckpointId,
                v.VerificationStatus, v.InvalidationReason ?? "verification_failed",
                "The dataset build failed lineage or consent verification and cannot be read.", ct);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            return await WriteErrorAsync(null, null, null, null, "invalid_arguments", ex.Message, ct);
        }
        catch (InvalidOperationException ex)
        {
            return await WriteErrorAsync(null, null, null, DatasetVerificationStatus.Invalidated,
                "operation_rejected", ex.Message, ct);
        }
        catch (InvalidAnalyticsEventException)
        {
            return await WriteErrorAsync(null, null, null, DatasetVerificationStatus.SourceUnavailable,
                "invalid_event_evidence", "The Analytics event store contains unsupported or incomplete provenance.", ct);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            return await WriteErrorAsync(null, null, null, DatasetVerificationStatus.SourceUnavailable,
                "database_unavailable", "The dataset databases could not be verified within the deadline.", ct);
        }
    }

    private static bool IsUnsignedInteger(string value) =>
        value.Length > 0 && value.All(char.IsAsciiDigit);

    private static int ParsePositiveId(string value)
    {
        var parsed = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return parsed > 0 ? parsed : throw new ArgumentException("Identifiers must be positive integers.");
    }

    private static int? ParseOptionalId(string value) =>
        value == "-" ? null : ParsePositiveId(value);

    private static DateTime ParseUtc(string value) =>
        DateTime.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            && parsed.Ticks % TimeSpan.TicksPerMicrosecond == 0
            ? parsed
            : throw new ArgumentException("Use a UTC timestamp ending in Z at microsecond precision.");

    private static string Required(string variable) =>
        Environment.GetEnvironmentVariable(variable) ?? throw new ArgumentException($"{variable} is required.");

    private static async Task WriteJsonStdoutAsync<T>(T payload, CancellationToken ct)
    {
        await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(), payload, CreationDelayJson.Options, ct);
        Console.WriteLine();
    }

    private static async Task<int> WriteErrorAsync(
        Guid? buildId,
        string? contract,
        Guid? checkpointId,
        string? status,
        string reason,
        string message,
        CancellationToken ct)
    {
        var error = new DatasetLineageErrorOutput(buildId, contract, checkpointId, status, reason, message);
        await JsonSerializer.SerializeAsync(Console.OpenStandardError(), error, CreationDelayJson.Options, ct);
        await Console.Error.WriteLineAsync();
        return 1;
    }
}
