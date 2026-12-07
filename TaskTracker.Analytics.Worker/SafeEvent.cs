using System.Globalization;
using System.Text.Json;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Analytics.Worker;

public sealed class InvalidAnalyticsEventException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed record SafeEvent(ClaimedEvent Envelope, int TaskId, int SourceId, long SubTaskVersion, string Payload)
{
    public bool IsWorkspace => Envelope.SourceType == "WorkspaceActivities";

    public static SafeEvent Parse(ClaimedEvent item)
    {
        if (item.SchemaVersion != 1) throw new InvalidAnalyticsEventException("unsupported_schema");
        if (item.Payload.Length > 16384 || item.AggregateId <= 0) throw InvalidPayload();

        var keys = item.SourceType switch
        {
            "TaskActivities" when Matches<TaskActivityType>(item.EventType, "task.activity.") =>
                new[] { "taskId", "activityId", "invitationId", "submissionId", "reviewId", "fromStatus", "toStatus" },
            "TaskPlanningSnapshots" when item.EventType == "task.plan.snapshot" =>
                ["taskId", "priority", "dueDate", "assignmentState", "isWorkspaceTask", "originalDueAtUtc",
                    "initialUtcOffsetMinutes", "initialPlannedCalendarDays", "initialPlannedDurationSeconds",
                    "initialVisibility", "initialTitleLength", "initialDescriptionLength"],
            "TaskPlanningRevisions" when item.EventType == "task.plan.revision" =>
                ["taskId", "revisionId", "revisionNumber", "priority", "dueDate"],
            "SubTaskActivities" when Matches<TaskActivityType>(item.EventType, "subtask.activity.") =>
                ["taskId", "subTaskId", "assignmentId", "activityId", "submissionId", "reviewId", "fromStatus", "toStatus"],
            "SubTaskPlanningSnapshots" when item.EventType == "subtask.plan.snapshot" =>
                ["taskId", "subTaskId", "priority", "dueDate", "isAssigned"],
            "SubTaskPlanningRevisions" when item.EventType == "subtask.plan.revision" =>
                ["taskId", "subTaskId", "subTaskVersion", "previousPriority", "priority", "previousDueDate", "dueDate", "assignmentChanged"],
            "WorkspaceActivities" when Matches<WorkspaceActivityType>(item.EventType, "workspace.activity.") => [],
            "WorkspaceMembers" when item.EventType == ClaimedEvent.ScopeInvalidated =>
                ["taskId", "workspaceId"],
            "TaskMlConsentEvents" when item.EventType is ClaimedEvent.OwnerGranted or ClaimedEvent.OwnerRevoked =>
                ["taskId", "consentEventId", "policyVersion"],
            "TaskCollaborativeMlConsentEvents" when item.EventType is ClaimedEvent.CollaborativeGranted or ClaimedEvent.CollaborativeRevoked =>
                ["taskId", "consentEventId", "policyVersion"],
            "SubTaskParticipationConsentEvents" when item.EventType is ClaimedEvent.ParticipationGranted or ClaimedEvent.ParticipationRevoked =>
                ["taskId", "subTaskId", "assignmentId", "consentEventId", "workingAccessEpochId", "policyVersion"],
            "TaskWorkingAccessEpochs" when item.EventType is ClaimedEvent.WorkingAccessEpochReset or ClaimedEvent.WorkingAccessEpochOpened =>
                ["taskId", "workingAccessEpochId", "epochSequence", "transitionType"],
            "TaskMessages" when item.EventType == "task.discussion.message_created" =>
                ["taskId", "messageId", "attachmentCount"],
            "TaskAttachments" when item.EventType is "task.attachment.added" or "task.attachment.deleted" =>
                ["taskId", "attachmentId", "kind", "messageId", "submissionId", "subTaskSubmissionId", "sizeBytes"],
            _ => throw new InvalidAnalyticsEventException("unsupported_event")
        };
        var aggregate = item.SourceType switch
        {
            "SubTaskActivities" or "SubTaskPlanningSnapshots" or "SubTaskPlanningRevisions" => "subtask",
            "WorkspaceActivities" => "workspace",
            _ => "task"
        };
        if (item.AggregateType != aggregate) throw InvalidPayload();
        if (aggregate == "workspace") return new(item, 0, 0, 0, "{}");

        var parts = item.SourceKey.Split(':');
        var revision = item.SourceType == "SubTaskPlanningRevisions";
        var memberInvalidation = item.SourceType == "WorkspaceMembers";
        long version = 0;
        var keyTaskId = 0;
        var expectedParts = memberInvalidation ? 3 : revision ? 2 : 1;
        if (parts.Length != expectedParts ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
            (revision && (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out version) || version <= 0)) ||
            (memberInvalidation && (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out version) || version < 0 ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out keyTaskId) || keyTaskId <= 0)))
            throw InvalidPayload();

        try
        {
            using var document = JsonDocument.Parse(item.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("taskId", out var task) ||
                task.ValueKind != JsonValueKind.Number || !task.TryGetInt32(out var taskId) || taskId <= 0 ||
                (memberInvalidation && keyTaskId != taskId) ||
                (aggregate == "task" && item.AggregateId != taskId) ||
                (aggregate == "subtask" && (!root.TryGetProperty("subTaskId", out var child) ||
                    child.ValueKind != JsonValueKind.Number || !child.TryGetInt32(out var childId) || childId != item.AggregateId)))
                throw InvalidPayload();

            if (memberInvalidation && (!root.TryGetProperty("workspaceId", out var ws) ||
                ws.ValueKind != JsonValueKind.Number || !ws.TryGetInt32(out var wsId) || wsId <= 0))
                throw InvalidPayload();

            var payload = new Dictionary<string, object?>();
            foreach (var key in keys)
                if (root.TryGetProperty(key, out var value)) payload.Add(key, Validate(key, value));
            return new(item, taskId, id, version, JsonSerializer.Serialize(payload));
        }
        catch (JsonException) { throw InvalidPayload(); }
    }

    private static object? Validate(string key, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (key is "isWorkspaceTask" or "isAssigned" or "assignmentChanged")
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw InvalidPayload();
        if (key is "dueDate" or "previousDueDate")
            return value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : throw InvalidPayload();
        if (key == "originalDueAtUtc")
            return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var deadline)
                ? deadline.UtcDateTime : throw InvalidPayload();
        if (key == "initialUtcOffsetMinutes")
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var offset) && offset is >= -720 and <= 840
                ? offset : throw InvalidPayload();
        if (key is "fromStatus" or "toStatus") return EnumValue<TaskStatus>(value);
        if (key is "priority" or "previousPriority") return EnumValue<TaskPriority>(value);
        if (key == "assignmentState") return EnumValue<TaskInitialAssignmentState>(value);
        if (key == "initialVisibility") return EnumValue<TaskVisibility>(value);
        if (key == "policyVersion")
            return value.ValueKind == JsonValueKind.String && value.GetString() is TaskMlConsentEvent.CurrentPolicyVersion or
                TaskCollaborativeMlConsentEvent.CurrentPolicyVersion or
                SubTaskParticipationConsentEvent.CurrentPolicyVersion ? value.GetString() : throw InvalidPayload();
        if (key == "transitionType")
            return value.ValueKind == JsonValueKind.String && value.GetString() is TaskWorkingAccessEpoch.TaskCreated or
                TaskWorkingAccessEpoch.InvitationAccepted or TaskWorkingAccessEpoch.WorkspaceJoined or
                TaskWorkingAccessEpoch.PermissionUpgraded or TaskWorkingAccessEpoch.PermissionDowngraded or
                TaskWorkingAccessEpoch.ParticipantRemoved or TaskWorkingAccessEpoch.WorkspaceMemberRemoved
                ? value.GetString()
                : throw InvalidPayload();
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number) ||
            (number < 0 && key is not ("initialPlannedCalendarDays" or "initialPlannedDurationSeconds")) ||
            (key == "kind" && number > (int)TaskAttachmentKind.SubTaskSubmission) ||
            (key is "workspaceId" or "assignmentId" or "workingAccessEpochId" or "epochSequence" && number <= 0)) throw InvalidPayload();
        return number;
    }

    private static string EnumValue<T>(JsonElement value) where T : struct, Enum =>
        value.ValueKind == JsonValueKind.String && IsEnum<T>(value.GetString()) ? value.GetString()! : throw InvalidPayload();

    private static bool Matches<T>(string input, string prefix) where T : struct, Enum =>
        input.StartsWith(prefix, StringComparison.Ordinal) && IsEnum<T>(input[prefix.Length..]);

    private static bool IsEnum<T>(string? value) where T : struct, Enum =>
        Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == value;

    private static InvalidAnalyticsEventException InvalidPayload() => new("invalid_payload");
}
