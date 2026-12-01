using System.Text.Json;
using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.Analytics.Worker;

internal static class EventPrefixOrdering
{
    private const int MaxOrderingBlock = 96;

    private sealed record Event(CheckpointEvent Evidence, JsonElement Payload)
    {
        public ClaimedEvent Envelope => Evidence.Event.Envelope;
        public DateTime Time => Envelope.OccurredAtUtc;
        public long? Version => Integer("revisionNumber") ?? Integer("subTaskVersion");
        public string? Text(string key) => Payload.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
        public long? Integer(string key) => Payload.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt64(out var number) ? number : null;
    }

    private sealed record Transaction(Guid Id, Event[] Events, DateTime Start, DateTime End,
        Dictionary<(string Type, int Id, string EventType), (long Min, long Max)> Versions);

    private sealed record Ordered<T>(T Item, int Layer, bool Ambiguous);

    internal static EventPrefix Build(KnowledgeCheckpoint checkpoint, DateTime prediction, CheckpointEvent[] observed)
    {
        var transactions = new List<Transaction>();
        foreach (var transaction in observed.GroupBy(e => e.Event.Envelope.CorrelationId))
        {
            var events = transaction.Where(e => e.Event.Envelope.OccurredAtUtc <= prediction && e.AvailableAtUtc <= prediction)
                .Select(Parse).ToArray();
            if (events.Length == 0) continue;
            var versions = events.Where(e => e.Version.HasValue)
                .GroupBy(e => (e.Envelope.AggregateType, e.Envelope.AggregateId, e.Envelope.EventType))
                .ToDictionary(g => g.Key, g => (g.Min(e => e.Version!.Value), g.Max(e => e.Version!.Value)));
            transactions.Add(new(transaction.Key, events, events.Min(e => e.Time), events.Max(e => e.Time), versions));
        }

        var ordered = new List<PrefixTransaction>(transactions.Count);
        var layer = 0;
        foreach (var block in OverlappingTransactions(transactions))
        {
            var placed = OrderBlock(block, TransactionBefore, x => x.Id);
            ordered.AddRange(placed.Select(t => new PrefixTransaction(t.Item.Id, layer + t.Layer, t.Ambiguous,
                OrderEvents(t.Item.Events))));
            layer += placed.Max(x => x.Layer) + 1;
        }

        var visible = transactions.SelectMany(t => t.Events).ToArray();
        var flags = new List<string>();
        if (visible.Length == 0) flags.Add("empty_prefix");
        if (!checkpoint.HasSourceTaskSnapshot) flags.Add("legacy_missing_source_task_snapshot");
        var taskCreated = visible.Where(e => e.Envelope.EventType == "task.activity.TaskCreated").ToArray();
        var taskSnapshot = visible.Where(e => e.Envelope.EventType == "task.plan.snapshot").ToArray();
        if (taskCreated.Length == 0) flags.Add("missing_task_creation");
        if (taskSnapshot.Length == 0) flags.Add("missing_task_snapshot");
        if (taskCreated.Length > 0 && taskSnapshot.Length > 0 &&
            (taskCreated.Length != 1 || taskSnapshot.Length != 1 || !Paired(taskCreated[0], taskSnapshot[0])))
            flags.Add("unverified_task_start");
        var missingSubtasks = visible.Where(e => e.Envelope.AggregateType == "subtask")
            .GroupBy(e => e.Envelope.AggregateId)
            .Where(g =>
            {
                var created = g.Where(e => e.Envelope.EventType == "subtask.activity.TaskCreated").ToArray();
                var snapshot = g.Where(e => e.Envelope.EventType == "subtask.plan.snapshot").ToArray();
                return created.Length != 1 || snapshot.Length != 1 || !Paired(created[0], snapshot[0]);
            }).Select(g => g.Key).Order().ToArray();
        if (missingSubtasks.Length > 0) flags.Add("missing_or_unverified_subtask_start");
        return new(checkpoint, prediction, flags, missingSubtasks, ordered);
    }

    private static bool Paired(Event create, Event snapshot) =>
        create.Envelope.CorrelationId == snapshot.Envelope.CorrelationId;

    private static Event Parse(CheckpointEvent evidence)
    {
        using var document = JsonDocument.Parse(evidence.Event.Payload);
        return new(evidence, document.RootElement.Clone());
    }

    private static IEnumerable<Transaction[]> OverlappingTransactions(List<Transaction> transactions)
    {
        var block = new List<Transaction>();
        DateTime end = default;
        foreach (var transaction in transactions.OrderBy(t => t.Start).ThenBy(t => t.End).ThenBy(t => t.Id))
        {
            if (block.Count > 0 && transaction.Start > end)
            {
                yield return block.ToArray();
                block.Clear();
            }
            block.Add(transaction);
            if (transaction.End > end) end = transaction.End;
        }
        if (block.Count > 0) yield return block.ToArray();
    }

    private static bool TransactionBefore(Transaction left, Transaction right)
    {
        if (left.End < right.Start) return true;
        if (right.End < left.Start) return false;
        if (left.Events.Length == 1 && right.Events.Length == 1 && EventBefore(left.Events[0], right.Events[0]))
            return true;
        return left.Versions.Any(v => right.Versions.TryGetValue(v.Key, out var other) && v.Value.Max < other.Min);
    }

    private static PrefixEvent[] OrderEvents(Event[] events)
    {
        var creationTimes = events.Where(e => IsCreate(e.Envelope.EventType))
            .GroupBy(e => (e.Envelope.AggregateType, e.Envelope.AggregateId))
            .ToDictionary(g => g.Key, g => g.Max(e => e.Time));
        var result = new List<PrefixEvent>(events.Length);
        var offset = 0;
        foreach (var bucket in events.GroupBy(e =>
            e.Envelope.EventType.EndsWith(".plan.snapshot", StringComparison.Ordinal) &&
            creationTimes.TryGetValue((e.Envelope.AggregateType, e.Envelope.AggregateId), out var creationTime) &&
            creationTime > e.Time ? creationTime : e.Time).OrderBy(g => g.Key))
        {
            var placed = OrderBlock(bucket.ToArray(), EventBefore, e => e.Envelope.EventId);
            result.AddRange(placed.Select((e, index) => new PrefixEvent(e.Item.Envelope.EventId,
                e.Item.Envelope.EventType, e.Item.Envelope.AggregateType, e.Item.Envelope.AggregateId, e.Item.Time,
                e.Item.Evidence.AvailableAtUtc, e.Item.Payload, e.Ambiguous ? null : offset + index, e.Ambiguous)));
            offset += placed.Length;
        }
        return result.ToArray();
    }

    private static bool EventBefore(Event left, Event right)
    {
        var a = left.Envelope;
        var b = right.Envelope;
        if (a.EventType == "task.activity.TaskCreated" && b.AggregateType == "subtask")
            return true;
        if (a.AggregateType != b.AggregateType || a.AggregateId != b.AggregateId)
            return false;
        if (IsCreate(a.EventType) && !IsCreate(b.EventType))
            return true;
        if (a.EventType.EndsWith(".plan.snapshot", StringComparison.Ordinal) &&
            b.EventType.EndsWith(".plan.revision", StringComparison.Ordinal))
            return true;
        if (a.EventType == b.EventType && left.Version is long earlier && right.Version is long later)
            return earlier < later;

        if (IsActivity(a.EventType, TaskActivityType.SubmissionCreated) &&
            (IsActivity(b.EventType, TaskActivityType.SubmissionApproved) || IsActivity(b.EventType, TaskActivityType.ChangesRequested)) &&
            left.Integer("submissionId") is long submission && right.Integer("submissionId") == submission)
            return true;

        if (a.CorrelationId == b.CorrelationId)
        {
            if (IsActivity(a.EventType, TaskActivityType.UserUnassigned) &&
                (IsActivity(b.EventType, TaskActivityType.ResponsibilityReset) || IsActivity(b.EventType, TaskActivityType.UserAssigned)))
                return true;
            if (IsActivity(a.EventType, TaskActivityType.ResponsibilityReset) && IsActivity(b.EventType, TaskActivityType.UserAssigned))
                return true;
        }

        var to = left.Text("toStatus");
        var from = right.Text("fromStatus");
        return to is not null && to == from && left.Text("fromStatus") is string old &&
            right.Text("toStatus") is string nextStatus && old != to && from != nextStatus && old != nextStatus;
    }

    private static bool IsCreate(string type) => IsActivity(type, TaskActivityType.TaskCreated);

    private static bool IsActivity(string type, TaskActivityType activity) =>
        type == "task.activity." + activity || type == "subtask.activity." + activity;

    private static Ordered<T>[] OrderBlock<T>(T[] items, Func<T, T, bool> precedes, Func<T, Guid> stableKey)
    {
        if (items.Length > MaxOrderingBlock)
            return items.OrderBy(stableKey).Select(x => new Ordered<T>(x, 0, true)).ToArray();

        var count = items.Length;
        var reachable = new bool[count, count];
        for (var i = 0; i < count; i++)
            for (var j = 0; j < count; j++)
                if (i != j) reachable[i, j] = precedes(items[i], items[j]);
        for (var k = 0; k < count; k++)
            for (var i = 0; i < count; i++)
                if (reachable[i, k])
                    for (var j = 0; j < count; j++)
                        reachable[i, j] |= reachable[k, j];

        if (Enumerable.Range(0, count).Any(i => reachable[i, i]))
            return items.OrderBy(stableKey).Select(x => new Ordered<T>(x, 0, true)).ToArray();

        var remaining = Enumerable.Range(0, count).ToHashSet();
        var ordered = new List<Ordered<T>>(count);
        for (var layer = 0; remaining.Count > 0; layer++)
        {
            var ready = remaining.Where(i => !remaining.Any(j => reachable[j, i]))
                .OrderBy(i => stableKey(items[i])).ToArray();
            foreach (var i in ready)
            {
                var ambiguous = Enumerable.Range(0, count).Any(j => i != j && !reachable[i, j] && !reachable[j, i]);
                ordered.Add(new(items[i], layer, ambiguous));
                remaining.Remove(i);
            }
        }
        return ordered.ToArray();
    }
}
