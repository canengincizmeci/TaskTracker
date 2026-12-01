using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskTracker.Analytics.Worker;

/// <summary>
/// Deterministic canonical serialization and SHA-256 / HMAC-SHA256 hashing for dataset_lineage_v1.
/// Specification version: dataset_canonical_sha256_v1.
///
/// Covered fields for dataset_content_hash:
/// - hash_spec_version, dataset_contract_version, event_schema_version, projection_schema_version,
///   feature_contract, feature_schema_version, label_contract, label_schema_version,
///   prediction_at_utc, label_cutoff_at_utc
/// - rows: canonically sorted by (subject_type, subject_key, prediction_at_utc, row_content_hash)
///   using Ordinal comparison, with each row's canonical predictor/label payload.
///
/// Explicitly excluded from dataset_content_hash:
/// - dataset_build_id, created_at_utc, knowledge_checkpoint_id, checkpoint capture timestamps,
///   consent_epoch, source_scope, and signature.
/// </summary>
public static class DatasetCanonicalHash
{
    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.Default
    };

    private static readonly JsonSerializerOptions NormalizedModelOptions = CreateNormalizedOptions();

    public sealed record ContentHashParameters(
        string DatasetContractVersion,
        int EventSchemaVersion,
        int? ProjectionSchemaVersion,
        string FeatureContract,
        int FeatureSchemaVersion,
        string? LabelContract,
        int? LabelSchemaVersion,
        DateTime? PredictionAtUtc,
        DateTime? LabelCutoffAtUtc);

    public sealed record CanonicalRowDescriptor<TRow>(
        string SubjectType,
        string SubjectKey,
        DateTime PredictionAtUtc,
        TRow CanonicalRowPayload);

    public sealed record CanonicalSourceEvent(
        Guid EventId,
        string EventType,
        int SchemaVersion,
        string AggregateType,
        DateTime OccurredAtUtc,
        Guid CorrelationId,
        Guid CausationId,
        string RawPayloadJson);

    public static byte[] SerializeCanonical<T>(T value)
    {
        using var document = JsonSerializer.SerializeToDocument(value, NormalizedModelOptions);
        return SerializeCanonicalElement(document.RootElement);
    }

    public static byte[] SerializeCanonicalJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return SerializeCanonicalElement(document.RootElement);
    }

    public static byte[] SerializeCanonicalElement(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer, CanonicalWriterOptions))
        {
            WriteCanonicalElement(writer, element);
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static string HashCanonical<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(SerializeCanonical(value)));

    /// <summary>
    /// Computes the sorted EventId membership SHA-256 digest.
    /// Matches KnowledgeCheckpointStore EventSetSha256 bit-for-bit when scoping a single checkpoint.
    /// </summary>
    public static string ComputeEventMembershipHash(IEnumerable<Guid> eventIds)
    {
        var sorted = eventIds.Distinct().Order().ToArray();
        return CreationDelayJson.Digest(sorted);
    }

    /// <summary>
    /// Computes the deterministic SHA-256 digest over Analytics event envelopes and canonicalized JSON payloads,
    /// ordered by EventId without wall-clock observation timestamps or user identifiers.
    /// </summary>
    public static string ComputeSourcePayloadHash(IEnumerable<CanonicalSourceEvent> events)
    {
        var ordered = events.OrderBy(e => e.EventId).ToArray();
        var buffer = new ArrayBufferWriter<byte>(Math.Max(256, ordered.Length * 192));
        using (var writer = new Utf8JsonWriter(buffer, CanonicalWriterOptions))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("events");
            writer.WriteStartArray();
            foreach (var item in ordered)
            {
                EnsureUtcMicroseconds(item.OccurredAtUtc);
                writer.WriteStartObject();
                writer.WriteString("aggregate_type", item.AggregateType);
                writer.WriteString("causation_id", FormatGuid(item.CausationId));
                writer.WriteString("correlation_id", FormatGuid(item.CorrelationId));
                writer.WriteString("event_id", FormatGuid(item.EventId));
                writer.WriteString("event_type", item.EventType);
                writer.WriteString("occurred_at_utc", FormatUtc(item.OccurredAtUtc));
                writer.WritePropertyName("payload");
                using (var payloadDoc = JsonDocument.Parse(item.RawPayloadJson))
                {
                    WriteCanonicalElement(writer, payloadDoc.RootElement);
                }
                writer.WriteNumber("schema_version", item.SchemaVersion);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("hash_spec_version", DatasetLineageVersions.HashSpec);
            writer.WriteEndObject();
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    public static string ComputeRowContentHash<TRow>(TRow canonicalRowPayload) =>
        HashCanonical(canonicalRowPayload);

    /// <summary>
    /// Sorts rows deterministically and computes the canonical dataset_content_hash.
    /// Input order never changes the resulting row list or content hash.
    /// </summary>
    public static (string DatasetContentHash, (CanonicalRowDescriptor<TRow> Descriptor, string RowHash)[] OrderedRows)
        ComputeDatasetContentHash<TRow>(ContentHashParameters parameters, IEnumerable<CanonicalRowDescriptor<TRow>> rows)
    {
        if (parameters.PredictionAtUtc is DateTime pred) EnsureUtcMicroseconds(pred);
        if (parameters.LabelCutoffAtUtc is DateTime cutoff) EnsureUtcMicroseconds(cutoff);

        var ordered = rows
            .Select(r =>
            {
                EnsureUtcMicroseconds(r.PredictionAtUtc);
                var rowBytes = SerializeCanonical(r.CanonicalRowPayload);
                var rowHash = Convert.ToHexStringLower(SHA256.HashData(rowBytes));
                return (Descriptor: r, RowBytes: rowBytes, RowHash: rowHash);
            })
            .OrderBy(x => x.Descriptor.SubjectType, StringComparer.Ordinal)
            .ThenBy(x => x.Descriptor.SubjectKey, StringComparer.Ordinal)
            .ThenBy(x => x.Descriptor.PredictionAtUtc.Ticks)
            .ThenBy(x => x.RowHash, StringComparer.Ordinal)
            .ToArray();

        var buffer = new ArrayBufferWriter<byte>(Math.Max(512, ordered.Length * 256));
        using (var writer = new Utf8JsonWriter(buffer, CanonicalWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("dataset_contract_version", parameters.DatasetContractVersion);
            writer.WriteNumber("event_schema_version", parameters.EventSchemaVersion);
            writer.WriteString("feature_contract", parameters.FeatureContract);
            writer.WriteNumber("feature_schema_version", parameters.FeatureSchemaVersion);
            writer.WriteString("hash_spec_version", DatasetLineageVersions.HashSpec);
            WriteNullableString(writer, "label_contract", parameters.LabelContract);
            WriteNullableUtc(writer, "label_cutoff_at_utc", parameters.LabelCutoffAtUtc);
            WriteNullableInt(writer, "label_schema_version", parameters.LabelSchemaVersion);
            WriteNullableUtc(writer, "prediction_at_utc", parameters.PredictionAtUtc);
            WriteNullableInt(writer, "projection_schema_version", parameters.ProjectionSchemaVersion);
            writer.WritePropertyName("rows");
            writer.WriteStartArray();
            foreach (var row in ordered)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("content");
                using (var doc = JsonDocument.Parse(row.RowBytes))
                {
                    WriteCanonicalElement(writer, doc.RootElement);
                }
                writer.WriteString("prediction_at_utc", FormatUtc(row.Descriptor.PredictionAtUtc));
                writer.WriteString("row_content_hash", row.RowHash);
                writer.WriteString("subject_key", row.Descriptor.SubjectKey);
                writer.WriteString("subject_type", row.Descriptor.SubjectType);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var contentHash = Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
        return (contentHash, ordered.Select(x => (x.Descriptor, x.RowHash)).ToArray());
    }

    public static string SignId(ReadOnlySpan<byte> key, string domain, int id) =>
        SignBytes(key, domain, Encoding.UTF8.GetBytes(id.ToString(CultureInfo.InvariantCulture)));

    public static DatasetSourceScope BuildScope(ReadOnlySpan<byte> key, CreationDelayScope scope)
    {
        var kind = (scope.WorkspaceId.HasValue, scope.TaskId.HasValue) switch
        {
            (false, false) => "user",
            (true, false) => "workspace",
            (false, true) => "task",
            (true, true) => "workspace_task"
        };
        var workspaceKey = scope.WorkspaceId is int ws ? SignId(key, "workspace", ws) : null;
        var taskKey = scope.TaskId is int task ? SignId(key, "task", task) : null;
        var scopePayload = string.Create(CultureInfo.InvariantCulture,
            $"{kind}:{scope.RequesterUserId}:{scope.WorkspaceId?.ToString(CultureInfo.InvariantCulture) ?? "-"}:{scope.TaskId?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        var scopeHash = SignBytes(key, "dataset_scope_v1", Encoding.UTF8.GetBytes(scopePayload));
        return new(kind, workspaceKey, taskKey, scopeHash);
    }

    public static string ComputeConsentEpoch(ReadOnlySpan<byte> key, string scopeHash, IReadOnlyList<string> taskConsentEpochs)
    {
        if (taskConsentEpochs.Count == 1)
            return taskConsentEpochs[0];
        var payload = SerializeCanonical(new { scope_hash = scopeHash, task_epochs = taskConsentEpochs });
        return SignBytes(key, "dataset_consent_epoch_v1", payload);
    }

    public static string SignManifest(ReadOnlySpan<byte> key, DatasetLineageManifest manifest) =>
        SignBytes(key, DatasetLineageVersions.Contract, SerializeCanonical(manifest));

    public static bool VerifyManifestSignature(ReadOnlySpan<byte> key, DatasetLineageManifest manifest, string signature)
    {
        if (signature is not { Length: 64 } || !signature.All(char.IsAsciiHexDigit))
            return false;
        var expected = SignManifest(key, manifest);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(signature.ToLowerInvariant()));
    }

    public static string SignBytes(ReadOnlySpan<byte> key, string purpose, ReadOnlySpan<byte> data)
    {
        var prefix = Encoding.ASCII.GetBytes(purpose + "\0");
        var tagged = new byte[prefix.Length + data.Length];
        prefix.CopyTo(tagged);
        data.CopyTo(tagged.AsSpan(prefix.Length));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, tagged));
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonicalElement(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteCanonicalElement(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer))
                    writer.WriteNumberValue(integer);
                else
                    writer.WriteRawValue(CanonicalNumber(element.GetRawText()));
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new InvalidOperationException($"Unsupported JSON value kind: {element.ValueKind}.");
        }
    }

    private static string CanonicalNumber(string raw)
    {
        var value = raw.AsSpan();
        var sign = value[0] == '-' ? "-" : "";
        value = value[sign.Length..];
        var exponentAt = value.IndexOfAny('e', 'E');
        var exponent = exponentAt < 0 ? BigInteger.Zero :
            BigInteger.Parse(value[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        if (exponentAt >= 0) value = value[..exponentAt];
        var dot = value.IndexOf('.');
        var coefficient = dot < 0 ? value.ToString() : string.Concat(value[..dot], value[(dot + 1)..]);
        var significant = coefficient.AsSpan().TrimStart('0');
        if (significant.IsEmpty) return "0";
        var decimalPosition = exponent + (dot < 0 ? coefficient.Length : dot) - (coefficient.Length - significant.Length);
        significant = significant.TrimEnd('0');

        // Keep ordinary dataset numbers in decimal notation. Normalize extreme exponents
        // without allocating an exponent-sized buffer or rounding through double/decimal.
        if (decimalPosition > -64 && decimalPosition <= 64)
        {
            var position = (int)decimalPosition;
            if (position <= 0) return sign + "0." + new string('0', -position) + significant.ToString();
            if (position >= significant.Length)
                return sign + significant.ToString() + new string('0', position - significant.Length);
            return sign + string.Concat(significant[..position], ".", significant[position..]);
        }

        var mantissa = significant.Length == 1 ? significant.ToString() : string.Concat(significant[..1], ".", significant[1..]);
        return sign + mantissa + "e" + (decimalPosition - 1).ToString(CultureInfo.InvariantCulture);
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, value);
    }

    private static void WriteNullableInt(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteNumber(name, value.Value);
    }

    private static void WriteNullableUtc(Utf8JsonWriter writer, string name, DateTime? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, FormatUtc(value.Value));
    }

    internal static void EnsureUtcMicroseconds(DateTime value)
    {
        if (value.Kind != DateTimeKind.Utc || value.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw new ArgumentException("Timestamps in canonical dataset lineage must be UTC at microsecond precision.");
    }

    internal static string FormatUtc(DateTime value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    private static string FormatGuid(Guid value) =>
        value.ToString("D", CultureInfo.InvariantCulture).ToLowerInvariant();

    private static JsonSerializerOptions CreateNormalizedOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            NumberHandling = JsonNumberHandling.Strict
        };
        options.Converters.Add(new CanonicalUtcDateTimeConverter());
        options.Converters.Add(new CanonicalDateOnlyConverter());
        options.Converters.Add(new CanonicalGuidConverter());
        options.Converters.Add(new CanonicalDecimalConverter());
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class CanonicalUtcDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var raw = reader.GetString() ?? throw new JsonException("Timestamp cannot be null.");
            if (!DateTime.TryParseExact(raw,
                ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var parsed) || parsed.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            {
                throw new JsonException("Invalid UTC timestamp.");
            }
            return parsed;
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            EnsureUtcMicroseconds(value);
            writer.WriteStringValue(FormatUtc(value));
        }
    }

    private sealed class CanonicalDateOnlyConverter : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateOnly.ParseExact(reader.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private sealed class CanonicalGuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Guid.Parse(reader.GetString()!, CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(FormatGuid(value));
    }

    private sealed class CanonicalDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }
}
