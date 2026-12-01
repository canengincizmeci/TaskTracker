namespace TaskTracker.Analytics.Worker;

internal static class TemporalFeatureBuilder
{
    internal static TemporalFeatureSet Build(EventPrefix prefix, ProcessProjection projection)
    {
        var prediction = prefix.PredictionAtUtc;
        var checkpoint = prefix.Checkpoint;
        var scope = new TemporalConsentScope(checkpoint.Scope.TaskId, checkpoint.Scope.WorkspaceId);
        var seen = new HashSet<Guid>();
        var events = prefix.Transactions.SelectMany(t => t.Events
                .Where(e => DeadlineReconstruction.IsRelevant(e) &&
                    e.OccurredAtUtc <= prediction && e.AvailableAtUtc <= prediction && seen.Add(e.EventId))
                .Select(e => (Command: t.CorrelationId, Event: e)))
            .ToLookup(pair => (pair.Event.AggregateType, pair.Event.AggregateId));
        var episodes = projection.Episodes.ToLookup(e => (e.SubjectType, e.SubjectKey));
        var stages = projection.Stages.ToLookup(s => s.EpisodeId);
        var submissions = projection.Submissions.ToLookup(s => s.EpisodeId);
        var assignments = projection.Assignments.ToLookup(a => (a.SubjectType, a.SubjectKey));

        var rows = new List<TemporalFeatureRow>(projection.Subjects.Count);
        foreach (var subject in projection.Subjects)
        {
            if (subject.HistoryQuality.Contains("subject_deleted")) continue;
            var key = (subject.SubjectType, subject.SubjectKey);
            var quality = new SortedSet<string>(subject.HistoryQuality, StringComparer.Ordinal);
            var ownEpisodes = episodes[key].ToArray();
            var ownStages = ownEpisodes.SelectMany(e => stages[e.EpisodeId]).ToArray();
            var ownSubmissions = ownEpisodes.SelectMany(e => submissions[e.EpisodeId]).ToArray();
            var ownAssignments = assignments[key].Count();
            var (deadline, original, current) = DeadlineReconstruction.Build(subject.SubjectType, events[key].ToArray(), prediction, quality);

            if (subject.SubjectType == "task") quality.Add("incomplete_task_scope");
            if (subject.HistoryQuality.Any(f => f is "ambiguous_event_order" or "ambiguous_command_order" or "ambiguous_activity_evidence"))
                quality.Add("order_ambiguous");
            if (quality.Overlaps(["incomplete_assignment_command", "conflicting_assignment_revision", "workspace_unassignment_cause_unverified"]))
                quality.Add("assignment_history_ambiguous");
            if (quality.Overlaps(["missing_or_conflicting_submission", "missing_or_conflicting_review"]))
                quality.Add("review_history_ambiguous");

            var verified = ownEpisodes.Length > 0 && !quality.Contains("history_gap");
            if (!verified && ownEpisodes.Length == 0) quality.Add("missing_initial_history");
            if (quality.Contains("history_gap")) quality.Add("feature_truncated_at_verified_boundary");
            var activeEpisode = verified ? ownEpisodes.SingleOrDefault(e => e.IsOpen == true) : null;
            var activeStage = activeEpisode == null ? null : stages[activeEpisode.EpisodeId].SingleOrDefault(s => s.IsActive == true);
            var elapsed = verified && ownStages.All(s => s.ElapsedSeconds.HasValue);

            var workflow = new TemporalWorkflowFeatures(
                activeEpisode == null ? null : DeadlineReconstruction.Seconds(activeEpisode.StartedAtUtc, prediction),
                activeStage?.ElapsedSeconds, elapsed ? ownStages.Sum(s => s.ElapsedSeconds) : null,
                verified ? ownEpisodes.Count(e => e.EndReason == "completed") : null,
                verified ? ownEpisodes.Count(e => e.StartReason == "reopened") : null,
                verified ? ownSubmissions.Length : null,
                verified ? ownSubmissions.Count(s => s.Decision == "changes_requested") : null,
                TimeIn("in_review"), TimeIn("rework"), TimeIn("in_progress"), TimeIn("awaiting_submission"),
                verified ? ownAssignments - 1 : null, subject.BlockedByOpenSubtasks);

            rows.Add(new(1, subject.SubjectType, subject.SubjectKey, checkpoint.CheckpointId, prediction, scope,
                checkpoint.ConsentEpochSha256, deadline, workflow,
                new(quality.ToArray(), original, current, verified ? "verified" : ownEpisodes.Length > 0 ? "truncated" : "unknown"),
                new("remaining_time_v1", activeEpisode != null, !verified ? "unverified_workflow" :
                    activeEpisode == null ? "no_active_episode" : "verified_active_episode"),
                new("bottleneck_v1", activeStage?.ElapsedSeconds != null, !verified ? "unverified_workflow" :
                    activeStage?.ElapsedSeconds == null ? "no_verified_active_stage" : "verified_active_stage")));

            decimal? TimeIn(string type) => elapsed ? ownStages.Where(s => s.StageType == type).Sum(s => s.ElapsedSeconds) : null;
        }
        return new("temporal_features_v1", 1, checkpoint.CheckpointId, checkpoint.KnowledgeCutoffUtc,
            checkpoint.EventSetSha256, prediction, rows);
    }
}
