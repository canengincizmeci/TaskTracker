using System.Security.Cryptography;
using System.Text.Json;
using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.Analytics.Worker;

public sealed record CreationDelayScope(int RequesterUserId, int? WorkspaceId = null, int? TaskId = null);

public sealed record CreationDelayRow(
    string TaskKey, DateTime PredictionAtUtc, Guid SnapshotEventId, DateTime CreatedAtUtc,
    int CreatedHourLocal, int CreatedDayOfWeek, int InitialUtcOffsetMinutes, DateTime OriginalDueAtUtc,
    bool HasInitialDueDate, TaskPriority InitialPriority, long InitialPlannedDurationSeconds,
    int InitialPlannedCalendarDays, TaskInitialAssignmentState InitialAssignmentState,
    TaskVisibility InitialVisibility, bool IsWorkspaceTask, int InitialTitleLength, int InitialDescriptionLength,
    DateTime CompletedAtUtc, bool IsLate, string OutcomeKind, DateTime LabelCutoffAtUtc,
    string? EligibilityReason, string DatasetVersion);

public sealed record CreationDelayLineage(int SourceTaskId, Guid SnapshotEventId, Guid CreationEventId,
    Guid CompletionEventId, IReadOnlyList<Guid> EventIds, string ConsentEpochSha256);

public sealed record CreationDelayManifest(string DatasetVersion, string GitSha, int EventSchemaVersion,
    string EligibilityPolicy, DateTime LabelCutoffAtUtc, CreationDelayScope Scope,
    string SourceCheckpointSha256, IReadOnlyList<CreationDelayLineage> Lineage,
    IReadOnlyDictionary<string, int> Exclusions);

// A signed manifest is a managed reference. It contains restricted lineage and no predictor rows.
public sealed record CreationDelayReference(CreationDelayManifest Manifest, string Signature);

internal static class CreationDelayJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    internal static string Digest<T>(T value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Options)));
}
