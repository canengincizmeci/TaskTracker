using TaskTracker.Core.Utilities.Enums;
using Activity = TaskTracker.Core.Utilities.Enums.TaskActivityType;
using Status = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Analytics.Worker;

internal static class ProcessProjectionReducer
{
    private sealed record Command(PrefixTransaction Transaction, PrefixEvent[] Events)
    {
        internal DateTime First => Events.Min(e => e.OccurredAtUtc);
        internal DateTime Last => Events.Max(e => e.OccurredAtUtc);
    }

    internal static ProcessProjection Build(EventPrefix prefix,
        IReadOnlyDictionary<(string Subject, int Activity), ProcessActivityEvidence> evidence)
    {
        var streams = new Dictionary<(string Type, int Key), List<Command>>();
        streams.Add(("task", prefix.Checkpoint.Scope.TaskId), []);
        var eventsSeen = new HashSet<Guid>();
        foreach (var transaction in prefix.Transactions)
        {
            var visible = transaction.Events.Where(e => e.OccurredAtUtc <= prefix.PredictionAtUtc &&
                e.AvailableAtUtc <= prefix.PredictionAtUtc && eventsSeen.Add(e.EventId));
            foreach (var subject in visible.GroupBy(e => (e.AggregateType, e.AggregateId)))
            {
                if (!streams.TryGetValue(subject.Key, out var commands))
                    streams.Add(subject.Key, commands = []);
                var relevant = subject.Where(IsRelevant).ToArray();
                if (relevant.Length != 0) commands.Add(new(transaction, relevant));
            }
        }

        var workspace = streams[("task", prefix.Checkpoint.Scope.TaskId)].SelectMany(c => c.Events)
            .Any(e => e.EventType == "task.plan.snapshot" && Boolean(e, "isWorkspaceTask") == true);
        var timelines = streams.OrderBy(x => x.Key.Type == "task" ? 0 : 1).ThenBy(x => x.Key.Key)
            .Select(pair => new Timeline(prefix, pair.Key.Type, pair.Key.Key, pair.Value, workspace, evidence)).ToArray();
        var children = timelines.Skip(1).ToArray();
        var task = timelines[0];
        var quality = new SortedSet<string>(prefix.HistoryFlags, StringComparer.Ordinal) { "observed_subtasks_only" };
        quality.UnionWith(timelines.SelectMany(t => t.Quality));
        bool? blocked = task.CanCompleteOrApprove switch
        {
            false => false,
            true when children.Any(c => c.KnownOpen == true) => true,
            true when children.All(c => c.KnownOpen == false) => false,
            _ => null
        };
        return new("process_projection_v1", 1, prefix.PredictionAtUtc, prefix.Checkpoint.CheckpointId,
            prefix.Checkpoint.EventSetSha256, quality.ToArray(),
            timelines.Select(t => new ProcessSubject(t.Type, t.Key, t == task ? null : task.Key,
                t == task ? blocked : null, t.Quality.ToArray())).ToArray(),
            timelines.SelectMany(t => t.Episodes).ToArray(), timelines.SelectMany(t => t.Stages).ToArray(),
            timelines.SelectMany(t => t.Assignments).ToArray(), timelines.SelectMany(t => t.Submissions).ToArray());
    }

    internal static bool IsWorkflowActivity(PrefixEvent e) => Kind(e) != null;

    private static bool IsRelevant(PrefixEvent e) => IsWorkflowActivity(e) ||
        e.EventType.EndsWith(".plan.snapshot", StringComparison.Ordinal) ||
        (e.EventType == "task.plan.revision" && Number(e, "revisionNumber") == 1) ||
        (e.EventType == "subtask.plan.revision" && Boolean(e, "assignmentChanged") == true);

    private static Activity? Kind(PrefixEvent e)
    {
        var stem = e.AggregateType == "task" ? "task.activity." : "subtask.activity.";
        if (!e.EventType.StartsWith(stem, StringComparison.Ordinal) ||
            !Enum.TryParse<Activity>(e.EventType.AsSpan(stem.Length), out var kind)) return null;
        return kind switch
        {
            Activity.TaskCreated or Activity.TaskReopened or Activity.TaskCompleted or Activity.TaskCancelled or
            Activity.TaskDeleted or Activity.UserAssigned or Activity.UserUnassigned or Activity.ResponsibilityReset or
            Activity.WorkStarted or Activity.SubmissionCreated or Activity.ChangesRequested or Activity.SubmissionApproved => kind,
            _ => null
        };
    }

    internal static int? Number(PrefixEvent e, string key) =>
        e.Payload.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;

    private static bool? Boolean(PrefixEvent e, string key) =>
        e.Payload.TryGetProperty(key, out var value) && value.ValueKind is System.Text.Json.JsonValueKind.True or
        System.Text.Json.JsonValueKind.False ? value.GetBoolean() : null;

    private static string? String(PrefixEvent e, string key) =>
        e.Payload.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString() : null;

    private static long? Version(PrefixEvent e) => e.Payload.TryGetProperty("subTaskVersion", out var value) &&
        value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static Guid InstanceId(Guid anchor, string discriminator)
    {
        var hash = CreationDelayJson.Digest(new { anchor, discriminator, projection = "process_projection_v1" });
        return Guid.ParseExact(hash[..32], "N");
    }

    private sealed class Timeline
    {
        private const string UnverifiedCommand = "command_atomicity_unverified";
        private readonly EventPrefix prefix;
        private readonly bool workspace;
        private readonly IReadOnlyDictionary<(string Subject, int Activity), ProcessActivityEvidence> evidence;
        private Status? status;
        private bool failed;
        private bool deleted;
        private int lastRevision;
        private long assignmentPlanVersion;
        private int? stageRevision;
        private int? openSubmissionId;
        private int? assignee;
        private string? responsibility;
        private DateTime? lastBoundary;

        internal string Type { get; }
        internal int Key { get; }
        internal SortedSet<string> Quality { get; } = new(StringComparer.Ordinal);
        internal List<ProcessEpisode> Episodes { get; } = [];
        internal List<ProcessStage> Stages { get; } = [];
        internal List<ProcessAssignment> Assignments { get; } = [];
        internal List<ProcessSubmission> Submissions { get; } = [];
        internal bool? KnownOpen => deleted ? false : failed || status == null ? null : IsOpen(status);
        internal bool? CanCompleteOrApprove => failed || status == null ? null : status == Status.InReview ||
            (status is Status.Pending or Status.InProgress && responsibility != "delegated");

        internal Timeline(EventPrefix prefix, string type, int key, List<Command> commands, bool workspace,
            IReadOnlyDictionary<(string Subject, int Activity), ProcessActivityEvidence> evidence)
        {
            this.prefix = prefix;
            this.evidence = evidence;
            this.workspace = workspace;
            Type = type;
            Key = key;
            if (type == "task" && !prefix.Checkpoint.HasSourceTaskSnapshot) Quality.Add("legacy_missing_source_task_snapshot");
            if (commands.Any(c => c.Events.Any(e => Kind(e) == Activity.TaskDeleted && Fact(e) != null)))
            {
                Quality.Add("subject_deleted");
                deleted = true;
                return;
            }
            var uncertain = AmbiguousCommands(commands);
            foreach (var command in commands)
            {
                if (type == "subtask" && command.Events.Any(e => Fact(e)?.ConcurrentParticipants == true))
                {
                    Fail("participant_workflow_requires_new_projection");
                    break;
                }
                if (uncertain.Contains(command.Transaction.CorrelationId))
                {
                    Fail("ambiguous_event_order");
                    break;
                }
                Quality.Add(UnverifiedCommand);
                Reduce(command);
                if (failed) break;
            }
            if (status == null) Quality.Add("missing_verified_start");
        }

        private static HashSet<Guid> AmbiguousCommands(List<Command> commands)
        {
            // Prefix ambiguity can involve irrelevant events or independent subjects. Only an
            // overlapping range of state-changing commands for the same subject can break its timeline.
            var ambiguous = new HashSet<Guid>();
            var block = new List<Command>();
            DateTime end = default;
            foreach (var command in commands.OrderBy(c => c.First).ThenBy(c => c.Last))
            {
                if (block.Count > 0 && command.First > end)
                {
                    MarkBlock();
                    block.Clear();
                }
                block.Add(command);
                if (command.Last > end) end = command.Last;
            }
            MarkBlock();
            return ambiguous;

            void MarkBlock()
            {
                if (block.Count > 1 && block.Any(c => c.Transaction.OrderAmbiguous))
                    ambiguous.UnionWith(block.Select(c => c.Transaction.CorrelationId));
            }
        }

        private ProcessActivityEvidence? Fact(PrefixEvent e) => Number(e, "activityId") is int id &&
            evidence.TryGetValue((Type, id), out var fact) && fact.AggregateId == Key && fact.ActivityType == Kind(e)
            ? fact : null;

        private void Reduce(Command command)
        {
            var activities = command.Events.Where(IsWorkflowActivity).ToArray();
            if (activities.Any(e => Fact(e) == null) || activities.GroupBy(Kind).Any(g => g.Count() > 1))
            {
                Fail("ambiguous_activity_evidence");
                return;
            }
            var create = Find(Activity.TaskCreated);
            var assign = Find(Activity.UserAssigned);
            var unassign = Find(Activity.UserUnassigned);
            var reset = Find(Activity.ResponsibilityReset);
            var snapshots = command.Events.Where(e => e.EventType.EndsWith(".plan.snapshot", StringComparison.Ordinal)).ToArray();
            var revisions = command.Events.Length - activities.Length - snapshots.Length;
            if (create != null || snapshots.Length != 0 || (Type == "task" && revisions > 0))
            {
                if (status != null || create == null || snapshots.Length != 1 || unassign != null || reset != null ||
                    activities.Length != (assign == null ? 1 : 2) || revisions != (Type == "task" ? 1 : 0))
                    Fail("incomplete_creation_command");
                else
                    Create(create, assign, snapshots[0]);
                return;
            }

            if (status == null)
            {
                Fail("missing_verified_start");
                return;
            }
            var assignmentEvents = new[] { assign, unassign, reset }.OfType<PrefixEvent>().ToArray();
            var transitions = activities.Except(assignmentEvents).ToArray();
            if (transitions.Length > 1 || (transitions.Length == 1 && assignmentEvents.Length > 0 &&
                (Kind(transitions[0]) != Activity.TaskReopened || assign != null || reset != null)))
            {
                Fail("ambiguous_command_order");
                return;
            }
            if (Type == "subtask" && revisions != (assignmentEvents.Length == 0 ? 0 : 1))
            {
                Fail("incomplete_assignment_command");
                return;
            }
            if (Type == "subtask" && revisions == 1)
            {
                var revision = command.Events.Single(e => e.EventType == "subtask.plan.revision");
                if (Version(revision) is not long version || version <= assignmentPlanVersion)
                {
                    Fail("conflicting_assignment_revision");
                    return;
                }
                assignmentPlanVersion = version;
            }
            if (assignmentEvents.Length > 0)
                Assign(assign, unassign, reset, assignmentEvents.Max(e => e.OccurredAtUtc));
            if (!failed && transitions.Length == 1)
                Transition(transitions[0]);

            PrefixEvent? Find(Activity type) => activities.FirstOrDefault(e => Kind(e) == type);
        }

        private void Create(PrefixEvent create, PrefixEvent? assign, PrefixEvent snapshot)
        {
            responsibility = assign == null ? "unassigned" : Role(Fact(assign)!.TargetIsOwner);
            var snapshotRole = Type == "task" ? String(snapshot, "assignmentState") switch
            {
                nameof(TaskInitialAssignmentState.Unassigned) => "unassigned",
                nameof(TaskInitialAssignmentState.SelfAssigned) => "owner_assigned",
                nameof(TaskInitialAssignmentState.Delegated) => "delegated",
                _ => null
            } : Boolean(snapshot, "isAssigned") switch { true => responsibility, false => "unassigned", _ => null };
            if (responsibility == null || snapshotRole != responsibility ||
                (Type == "subtask" && Boolean(snapshot, "isAssigned") != (assign != null)))
            {
                Fail("incomplete_assignment_command");
                return;
            }
            status = Status.Pending;
            assignee = assign == null ? null : Fact(assign)!.TargetUserId;
            lastBoundary = create.OccurredAtUtc;
            StartAssignment(create.OccurredAtUtc, assign == null ? "initial_unassigned" : "first_assignment", false);
            StartEpisode(create, "created");
        }

        private void Assign(PrefixEvent? assign, PrefixEvent? unassign, PrefixEvent? reset, DateTime time)
        {
            var newRole = assign == null ? "unassigned" : Role(Fact(assign)!.TargetIsOwner);
            var priorAssignee = unassign == null ? null : Fact(unassign)!.TargetUserId;
            var newAssignee = assign == null ? null : Fact(assign)!.TargetUserId;
            if (time < lastBoundary || (assign != null && !IsOpen(status)) || status == Status.InReview ||
                (assign == null && unassign == null) || (status == Status.InProgress) != (reset != null) ||
                (reset != null && !CheckStatus(reset, Status.InProgress, Status.Pending)) ||
                (unassign != null && priorAssignee == null) || assignee != priorAssignee ||
                assignee == newAssignee || newRole == null)
            {
                Fail("incomplete_assignment_command");
                return;
            }
            if (unassign != null && assign == null && Type == "subtask" && workspace)
                Quality.Add("workspace_unassignment_cause_unverified");
            responsibility = newRole;
            assignee = newAssignee;
            if (reset != null) status = Status.Pending;
            var reason = unassign == null ? (Assignments.Count == 1 ? "first_assignment" : "assigned_after_unassignment")
                : assign == null ? "unassigned" : "reassigned";
            Assignments[^1] = Assignments[^1] with { EndedAtUtc = time };
            StartAssignment(time, reason, reset != null);
            lastBoundary = time;
            stageRevision = null;
            openSubmissionId = null;
            if (IsOpen(status))
                ChangeStage((assign ?? unassign)!.EventId, time, PendingStage(), "assignment_changed");
        }

        private void Transition(PrefixEvent e)
        {
            var kind = Kind(e)!.Value;
            var fact = Fact(e)!;
            var time = e.OccurredAtUtc;
            if (time < lastBoundary || status == null || String(e, "fromStatus") != status.ToString())
            {
                Fail("conflicting_status_history");
                return;
            }
            var next = kind switch
            {
                Activity.WorkStarted when status == Status.Pending &&
                    (assignee is int assigned ? fact.ActorUserId == assigned : fact.ActorIsOwner) => Status.InProgress,
                Activity.SubmissionCreated when status == Status.InProgress && responsibility == "delegated" &&
                    fact.ActorUserId == assignee => Status.InReview,
                Activity.ChangesRequested when status == Status.InReview && fact.ActorIsOwner => Status.InProgress,
                Activity.SubmissionApproved when status == Status.InReview && fact.ActorIsOwner => Status.Completed,
                Activity.TaskCompleted when status is Status.Pending or Status.InProgress &&
                    responsibility != "delegated" => Status.Completed,
                Activity.TaskCancelled when IsOpen(status) => Status.Cancelled,
                Activity.TaskReopened when !IsOpen(status) => Status.Pending,
                _ => (Status?)null
            };
            if (next == null || !CheckStatus(e, status.Value, next.Value))
            {
                Fail("conflicting_status_history");
                return;
            }
            if (kind == Activity.SubmissionCreated && !Submit(e, fact)) return;
            if (kind is Activity.SubmissionApproved or Activity.ChangesRequested && !Review(e, fact, kind)) return;
            status = next;
            lastBoundary = time;
            switch (kind)
            {
                case Activity.WorkStarted:
                    ChangeStage(e.EventId, time, responsibility == "delegated" ? "awaiting_submission" : "in_progress", "work_started");
                    break;
                case Activity.SubmissionCreated:
                    ChangeStage(e.EventId, time, "in_review", "submission_created");
                    break;
                case Activity.ChangesRequested:
                    ChangeStage(e.EventId, time, "rework", "changes_requested");
                    break;
                case Activity.TaskReopened:
                    stageRevision = null;
                    openSubmissionId = null;
                    StartEpisode(e, "reopened");
                    break;
                case Activity.TaskCancelled:
                    CloseEpisode(time, "cancelled", null);
                    break;
                case Activity.TaskCompleted:
                    CloseEpisode(time, "completed", "direct");
                    break;
                case Activity.SubmissionApproved:
                    CloseEpisode(time, "completed", "review_approved");
                    break;
            }
        }

        private bool Submit(PrefixEvent e, ProcessActivityEvidence fact)
        {
            if (fact.SubmissionId is not int id || id != Number(e, "submissionId") || fact.SubmissionRevision is not int revision ||
                revision != lastRevision + 1 || openSubmissionId != null)
                return Fail("missing_or_conflicting_submission");
            lastRevision = revision;
            stageRevision = revision;
            openSubmissionId = id;
            Submissions.Add(new(Episodes[^1].EpisodeId, Assignments.Count, e.EventId.ToString("D"), revision,
                e.OccurredAtUtc, null, null, null));
            return true;
        }

        private bool Review(PrefixEvent e, ProcessActivityEvidence fact, Activity kind)
        {
            if (openSubmissionId is not int id || fact.ReviewId is not int review ||
                id != fact.SubmissionId || id != Number(e, "submissionId") || review != Number(e, "reviewId") ||
                id != fact.ReviewedSubmissionId || fact.SubmissionRevision != stageRevision)
                return Fail("missing_or_conflicting_review");
            Submissions[^1] = Submissions[^1] with
            {
                ReviewKey = e.EventId.ToString("D"), ReviewedAtUtc = e.OccurredAtUtc,
                Decision = kind == Activity.SubmissionApproved ? "approved" : "changes_requested"
            };
            openSubmissionId = null;
            return true;
        }

        private void StartAssignment(DateTime time, string reason, bool reset) =>
            Assignments.Add(new(Type, Key, Assignments.Count + 1, time, null, responsibility!, reason, reset, Quality.ToArray()));

        private void StartEpisode(PrefixEvent e, string reason)
        {
            Episodes.Add(new(InstanceId(e.EventId, "episode"), Type, Key, e.OccurredAtUtc, null, reason, null,
                null, true, Quality.ToArray(), prefix.Checkpoint.CheckpointId));
            EnterStage(e.EventId, e.OccurredAtUtc, PendingStage());
        }

        private void CloseEpisode(DateTime time, string reason, string? completion)
        {
            ExitStage(time, reason);
            Episodes[^1] = Episodes[^1] with { EndedAtUtc = time, EndReason = reason, CompletionKind = completion, IsOpen = false };
            openSubmissionId = null;
        }

        private void ChangeStage(Guid anchor, DateTime time, string type, string exit)
        {
            ExitStage(time, exit);
            EnterStage(anchor, time, type);
        }

        private void EnterStage(Guid anchor, DateTime time, string type) => Stages.Add(new(
            InstanceId(anchor, "stage"), Episodes[^1].EpisodeId, type, time, null,
            Elapsed(time, prefix.PredictionAtUtc), null, Assignments.Count, stageRevision, true, Quality.ToArray()));

        private void ExitStage(DateTime time, string reason) => Stages[^1] = Stages[^1] with
        {
            ExitedAtUtc = time, ExitKind = reason, IsActive = false, ElapsedSeconds = Elapsed(Stages[^1].EnteredAtUtc, time)
        };

        private bool Fail(string reason)
        {
            failed = true;
            Quality.Add(reason);
            Quality.Add("history_gap");
            if (Episodes.Count > 0 && Episodes[^1].IsOpen == true)
            {
                Episodes[^1] = Episodes[^1] with { IsOpen = null, HistoryQuality = Quality.ToArray() };
                Stages[^1] = Stages[^1] with { IsActive = null, ElapsedSeconds = null, HistoryQuality = Quality.ToArray() };
            }
            if (Assignments.Count > 0)
                Assignments[^1] = Assignments[^1] with { HistoryQuality = Quality.ToArray() };
            return false;
        }

        private string PendingStage() => responsibility == "unassigned" ? "unassigned_pending" : "awaiting_first_action";
        private static string? Role(bool? owner) => owner switch { true => "owner_assigned", false => "delegated", _ => null };
        private static bool IsOpen(Status? value) => value is Status.Pending or Status.InProgress or Status.InReview;
        private static bool CheckStatus(PrefixEvent e, Status from, Status to) =>
            String(e, "fromStatus") == from.ToString() && String(e, "toStatus") == to.ToString();
        private static decimal Elapsed(DateTime start, DateTime end) => (end - start).Ticks / (decimal)TimeSpan.TicksPerSecond;
    }
}
