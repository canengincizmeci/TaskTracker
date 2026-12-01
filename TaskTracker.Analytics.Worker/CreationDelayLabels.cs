using System.Text.Json;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Analytics.Worker;

internal sealed record CreationDelayActivity(int Id, DateTime OccurredAtUtc, TaskActivityType Type,
    TaskStatus? From, TaskStatus? To, int? SubmissionId, int? ReviewId, bool ValidReferences);

internal sealed record CreationDelayEvidence(ClaimedEvent Event, bool HasTaskScope, bool HasMatchingReceipt);

internal sealed record CreationDelayExample(CreationDelayRow Row, SafeEvent[] Events, Guid CreationId, Guid CompletionId);

internal static class CreationDelayLabels
{
    internal const string Version = "creation_delay_v1";
    internal const string Policy = "single_verified_episode_at_cutoff_v1";

    internal static readonly TaskActivityType[] LifecycleTypes =
    [
        TaskActivityType.TaskCreated, TaskActivityType.WorkStarted, TaskActivityType.ResponsibilityReset,
        TaskActivityType.SubmissionCreated, TaskActivityType.ChangesRequested, TaskActivityType.SubmissionApproved,
        TaskActivityType.TaskCompleted, TaskActivityType.TaskCancelled, TaskActivityType.TaskReopened,
        TaskActivityType.TaskDeleted
    ];

    internal static (CreationDelayExample? Example, string? Reason) Evaluate(int taskId, string taskKey,
        DateTime createdAtUtc, DateTime cutoffUtc, TaskPlanningSnapshot? initial,
        IReadOnlyList<CreationDelayActivity> history, IReadOnlyList<CreationDelayEvidence> input)
    {
        if (initial is null) return (null, "missing_initial_snapshot");
        if (!initial.InitialDueDate.HasValue || !initial.OriginalDueAtUtc.HasValue)
            return (null, "missing_initial_deadline");

        var distinct = input.Distinct().ToArray();
        if (distinct.Any(e => !e.HasTaskScope || !e.HasMatchingReceipt || e.Event.OccurredAtUtc > cutoffUtc) ||
            distinct.Select(e => e.Event.EventId).Distinct().Count() != distinct.Length)
            return (null, "invalid_analytics_provenance");

        SafeEvent[] events;
        try { events = distinct.Select(e => SafeEvent.Parse(e.Event)).ToArray(); }
        catch (InvalidAnalyticsEventException) { return (null, "invalid_analytics_provenance"); }
        if (events.Any(e => e.TaskId != taskId)) return (null, "invalid_analytics_provenance");

        var snapshots = events.Where(e => e.Envelope.EventType == "task.plan.snapshot").ToArray();
        if (snapshots.Length == 0) return (null, "analytics_snapshot_missing");
        if (snapshots.Length != 1 || snapshots[0].SourceId != initial.Id ||
            snapshots[0].Envelope.OccurredAtUtc != createdAtUtc || initial.CreatedAtUtc != createdAtUtc)
            return (null, "inconsistent_initial_snapshot");
        var snapshot = snapshots[0];
        if (!MatchesSnapshot(snapshot, initial))
            return (null, "incomplete_or_inconsistent_snapshot_payload");

        var activities = events.Where(e => e.Envelope.SourceType == "TaskActivities")
            .OrderBy(e => e.Envelope.OccurredAtUtc).ThenBy(e => e.SourceId).ToArray();
        if (activities.Length != history.Count || activities.Length == 0 ||
            !activities.Zip(history).All(pair => MatchesActivity(pair.First, pair.Second)))
            return (null, "incomplete_or_inconsistent_lifecycle");

        var first = history[0];
        if (first.Type != TaskActivityType.TaskCreated || first.OccurredAtUtc != createdAtUtc ||
            first.From is not null || first.To is not (null or TaskStatus.Pending) ||
            snapshot.Envelope.CorrelationId == Guid.Empty ||
            snapshot.Envelope.CorrelationId != activities[0].Envelope.CorrelationId)
            return (null, "unverified_creation_command");

        var status = TaskStatus.Pending;
        int? activeSubmission = null;
        var reopened = false;
        for (var index = 1; index < history.Count; index++)
        {
            var activity = history[index];
            if (activity.Type == TaskActivityType.TaskDeleted) return (null, "deleted");
            if (activity.From != status || !IsTransition(activity, activeSubmission))
                return (null, "incomplete_or_inconsistent_lifecycle");
            status = activity.To!.Value;
            if (activity.Type == TaskActivityType.TaskReopened) reopened = true;
            activeSubmission = status == TaskStatus.InReview ? activity.SubmissionId : null;
        }

        if (status == TaskStatus.Cancelled) return (null, "cancelled");
        if (reopened) return (null, status == TaskStatus.Completed
            ? "reopened_ambiguous_lifecycle" : "reopened_unfinished");
        if (status != TaskStatus.Completed) return (null, "unfinished");

        var completion = activities[^1];
        var completedAt = completion.Envelope.OccurredAtUtc;
        var row = ReadRow(snapshot, taskKey, cutoffUtc, completedAt,
            history[^1].Type == TaskActivityType.SubmissionApproved ? "completed_review_approved" : "completed_direct");
        return (new(row, [snapshot, .. activities], activities[0].Envelope.EventId, completion.Envelope.EventId), null);
    }

    private static bool IsTransition(CreationDelayActivity a, int? activeSubmission) => a.Type switch
    {
        TaskActivityType.WorkStarted => (a.From, a.To) == (TaskStatus.Pending, TaskStatus.InProgress),
        TaskActivityType.ResponsibilityReset => (a.From, a.To) == (TaskStatus.InProgress, TaskStatus.Pending),
        TaskActivityType.SubmissionCreated => (a.From, a.To) == (TaskStatus.InProgress, TaskStatus.InReview) &&
            a.SubmissionId.HasValue && !a.ReviewId.HasValue,
        TaskActivityType.ChangesRequested => (a.From, a.To) == (TaskStatus.InReview, TaskStatus.InProgress) &&
            activeSubmission.HasValue && a.SubmissionId == activeSubmission && a.ReviewId.HasValue,
        TaskActivityType.SubmissionApproved => (a.From, a.To) == (TaskStatus.InReview, TaskStatus.Completed) &&
            activeSubmission.HasValue && a.SubmissionId == activeSubmission && a.ReviewId.HasValue,
        TaskActivityType.TaskCompleted => (a.From is TaskStatus.Pending or TaskStatus.InProgress) && a.To == TaskStatus.Completed,
        TaskActivityType.TaskCancelled => (a.From is TaskStatus.Pending or TaskStatus.InProgress or TaskStatus.InReview) &&
            a.To == TaskStatus.Cancelled,
        TaskActivityType.TaskReopened => (a.From is TaskStatus.Completed or TaskStatus.Cancelled) && a.To == TaskStatus.Pending,
        _ => false
    };

    private static bool MatchesSnapshot(SafeEvent snapshot, TaskPlanningSnapshot source)
    {
        using var document = JsonDocument.Parse(snapshot.Payload);
        var payload = document.RootElement;
        return source.InitialPlannedCalendarDays.HasValue && source.InitialPlannedDurationSeconds.HasValue &&
            FieldEquals(payload, "priority", source.InitialPriority) &&
            FieldEquals(payload, "dueDate", source.InitialDueDate) &&
            FieldEquals(payload, "assignmentState", source.InitialAssignmentState) &&
            FieldEquals(payload, "isWorkspaceTask", source.IsWorkspaceTask) &&
            FieldEquals(payload, "originalDueAtUtc", source.OriginalDueAtUtc) &&
            FieldEquals(payload, "initialUtcOffsetMinutes", source.InitialUtcOffsetMinutes) &&
            FieldEquals(payload, "initialPlannedCalendarDays", source.InitialPlannedCalendarDays) &&
            FieldEquals(payload, "initialPlannedDurationSeconds", source.InitialPlannedDurationSeconds) &&
            FieldEquals(payload, "initialVisibility", source.InitialVisibility) &&
            FieldEquals(payload, "initialTitleLength", source.InitialTitleLength) &&
            FieldEquals(payload, "initialDescriptionLength", source.InitialDescriptionLength);
    }

    private static bool MatchesActivity(SafeEvent item, CreationDelayActivity source)
    {
        using var document = JsonDocument.Parse(item.Payload);
        var payload = document.RootElement;
        return source.ValidReferences && item.SourceId == source.Id && item.Envelope.OccurredAtUtc == source.OccurredAtUtc &&
            item.Envelope.EventType == "task.activity." + source.Type &&
            FieldEquals(payload, "activityId", source.Id) && FieldEquals(payload, "fromStatus", source.From) &&
            FieldEquals(payload, "toStatus", source.To) && FieldEquals(payload, "submissionId", source.SubmissionId) &&
            FieldEquals(payload, "reviewId", source.ReviewId);
    }

    private static bool FieldEquals<T>(JsonElement payload, string name, T expected) =>
        payload.TryGetProperty(name, out var value) &&
        (value.ValueKind == JsonValueKind.Null ? expected is null :
            EqualityComparer<T>.Default.Equals(value.Deserialize<T>(CreationDelayJson.Options), expected));

    private static CreationDelayRow ReadRow(SafeEvent snapshot, string taskKey, DateTime cutoff, DateTime completed, string outcome)
    {
        using var document = JsonDocument.Parse(snapshot.Payload);
        var payload = document.RootElement;
        var created = snapshot.Envelope.OccurredAtUtc;
        var due = payload.GetProperty("originalDueAtUtc").GetDateTime();
        var offset = payload.GetProperty("initialUtcOffsetMinutes").GetInt32();
        var local = created.AddMinutes(offset);
        return new(taskKey, created, snapshot.Envelope.EventId, created, local.Hour, (int)local.DayOfWeek, offset, due, true,
            payload.GetProperty("priority").Deserialize<TaskPriority>(CreationDelayJson.Options),
            payload.GetProperty("initialPlannedDurationSeconds").GetInt64(),
            payload.GetProperty("initialPlannedCalendarDays").GetInt32(),
            payload.GetProperty("assignmentState").Deserialize<TaskInitialAssignmentState>(CreationDelayJson.Options),
            payload.GetProperty("initialVisibility").Deserialize<TaskVisibility>(CreationDelayJson.Options),
            payload.GetProperty("isWorkspaceTask").GetBoolean(), payload.GetProperty("initialTitleLength").GetInt32(),
            payload.GetProperty("initialDescriptionLength").GetInt32(), completed, completed > due, outcome, cutoff, null, Version);
    }
}
