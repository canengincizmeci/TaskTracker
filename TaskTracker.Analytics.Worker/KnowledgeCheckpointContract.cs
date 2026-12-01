using System.Text.Json;

namespace TaskTracker.Analytics.Worker;

public sealed record KnowledgeScope(int RequesterUserId, int TaskId, int? WorkspaceId = null);

public sealed record KnowledgeCheckpoint(Guid CheckpointId, DateTime CreatedAtUtc, DateTime KnowledgeCutoffUtc,
    KnowledgeScope Scope, string ConsentEpochSha256, string EventSetSha256, string ContentSha256,
    int EventCount, int EventSchemaVersion, int ProjectionVersion, bool HasSourceTaskSnapshot);

public sealed record PrefixEvent(Guid EventId, string EventType, string AggregateType, int AggregateId,
    DateTime OccurredAtUtc, DateTime AvailableAtUtc, JsonElement Payload, int? Order,
    bool OrderAmbiguous);

public sealed record PrefixTransaction(Guid CorrelationId, int OrderLayer, bool OrderAmbiguous,
    IReadOnlyList<PrefixEvent> Events);

public sealed record EventPrefix(KnowledgeCheckpoint Checkpoint, DateTime PredictionAtUtc,
    IReadOnlyList<string> HistoryFlags, IReadOnlyList<int> SubtasksWithMissingStart,
    IReadOnlyList<PrefixTransaction> Transactions);

internal sealed record CheckpointEvent(SafeEvent Event, DateTime AvailableAtUtc);
