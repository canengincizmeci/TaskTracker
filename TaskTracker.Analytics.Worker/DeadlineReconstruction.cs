using System.Globalization;
using System.Text.Json;

namespace TaskTracker.Analytics.Worker;

internal static class DeadlineReconstruction
{
    private sealed record Revision(long Version, DateTime At, bool HasDue, DateOnly? Due,
        bool HasBefore, DateOnly? Before, Guid CommandId);

    internal static bool IsRelevant(PrefixEvent e) => e.EventType is
        "task.plan.snapshot" or "subtask.plan.snapshot" or "task.plan.revision" or "subtask.plan.revision" or
        "task.activity.TaskCreated" or "subtask.activity.TaskCreated" or
        "task.activity.TaskDetailsUpdated" or "subtask.activity.TaskDetailsUpdated";

    internal static (TemporalDeadlineFeatures Features, string Original, string Current) Build(string type,
        IReadOnlyList<(Guid Command, PrefixEvent Event)> events, DateTime prediction, SortedSet<string> quality)
    {
        var task = type == "task";
        var snapshot = events.Where(e => e.Event.EventType == type + ".plan.snapshot").ToArray();
        var creation = events.Where(e => e.Event.EventType == type + ".activity.TaskCreated").ToArray();
        var originalKnown = snapshot.Length == 1 && creation.Length == 1 && snapshot[0].Command == creation[0].Command;
        DateOnly? originalDate = null;
        DateTime? originalInstant = null;
        if (originalKnown)
        {
            originalKnown = ReadDate(snapshot[0].Event, "dueDate", out originalDate);
            if (task && originalDate.HasValue && snapshot[0].Event.Payload.TryGetProperty("originalDueAtUtc", out var instant) &&
                instant.ValueKind == JsonValueKind.String && instant.TryGetDateTimeOffset(out var parsed))
                originalInstant = parsed.UtcDateTime;
        }
        if (!originalKnown) quality.Add("missing_initial_history");

        var revisionEvents = events.Where(e => e.Event.EventType == type + ".plan.revision").ToArray();
        var revisions = revisionEvents.Select(e =>
        {
            var payload = e.Event.Payload;
            var version = payload.TryGetProperty(task ? "revisionNumber" : "subTaskVersion", out var field) &&
                field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var number) ? number : 0;
            var hasDue = ReadDate(e.Event, "dueDate", out var due);
            var hasBefore = ReadDate(e.Event, "previousDueDate", out var before);
            return new Revision(version, e.Event.OccurredAtUtc, hasDue, due, hasBefore, before, e.Command);
        }).OrderBy(r => r.Version).ToArray();

        var orderAmbiguous = revisions.Any(r => r.Version <= 0) ||
            revisions.GroupBy(r => r.CommandId).Any(g => g.Count() > 1) ||
            revisions.Zip(revisions.Skip(1)).Any(pair => pair.First.Version == pair.Second.Version || pair.First.At > pair.Second.At) ||
            (originalKnown && revisions.Any(r => r.At < creation[0].Event.OccurredAtUtc));
        var revisionCommands = revisionEvents.Select(e => e.Command).ToHashSet();
        var unmatchedUpdates = events.Where(e => e.Event.EventType == type + ".activity.TaskDetailsUpdated" &&
            !revisionCommands.Contains(e.Command)).Select(e => e.Event.OccurredAtUtc).ToArray();
        var incomplete = !originalKnown || orderAmbiguous || unmatchedUpdates.Length > 0;
        if (snapshot.Length + revisionEvents.Length + unmatchedUpdates.Length > 0)
            quality.Add("command_atomicity_unverified");
        var currentKnown = originalKnown;
        var currentDate = originalDate;
        var currentUsesOriginalInstant = originalKnown;
        var latestDateEvidenceAt = originalKnown ? snapshot[0].Event.OccurredAtUtc : (DateTime?)null;
        var count = 0;
        DateTime? last = null;
        long versionBefore = 0;

        if (orderAmbiguous)
        {
            quality.Add("order_ambiguous");
            currentKnown = false;
        }
        else
        {
            foreach (var revision in revisions)
            {
                var isInitial = task && revision.Version == 1;
                if (isInitial)
                {
                    if (originalKnown && (snapshot[0].Command != revision.CommandId ||
                        (revision.HasDue && revision.Due != originalDate)))
                    {
                        originalKnown = false;
                        originalInstant = null;
                        incomplete = true;
                        currentKnown = false;
                        currentUsesOriginalInstant = false;
                        quality.Add("missing_initial_history");
                        versionBefore = revision.Version;
                        continue;
                    }
                    currentUsesOriginalInstant = originalKnown;
                    if (originalKnown && !revision.HasDue)
                    {
                        versionBefore = revision.Version;
                        continue;
                    }
                }
                else
                {
                    var oldDateVerified = task
                        ? currentKnown && (revision.Version == versionBefore + 1 || (versionBefore == 0 && revision.Version == 2))
                        : currentKnown && revision.HasBefore && revision.Before == currentDate;
                    if (!oldDateVerified || !revision.HasDue) incomplete = true;
                    if (oldDateVerified && revision.HasDue && currentDate != revision.Due)
                    {
                        count++;
                        last = revision.At;
                    }
                    // Returning to the original calendar date does not reestablish its original UTC instant.
                    if (!oldDateVerified || !revision.HasDue || currentDate != revision.Due)
                        currentUsesOriginalInstant = false;
                }
                versionBefore = revision.Version;
                currentKnown = revision.HasDue;
                currentDate = revision.Due;
                latestDateEvidenceAt = revision.At;
            }

            if (unmatchedUpdates.Any(time => latestDateEvidenceAt == null || time >= latestDateEvidenceAt))
            {
                if (unmatchedUpdates.Any(time => time == latestDateEvidenceAt)) quality.Add("order_ambiguous");
                currentKnown = false;
            }
        }

        if (!originalKnown || originalDate.HasValue && !originalInstant.HasValue)
            quality.Add("original_due_unverifiable");
        if (incomplete) quality.Add("deadline_history_incomplete");
        var currentInstant = currentKnown && currentUsesOriginalInstant && unmatchedUpdates.Length == 0 ? originalInstant : null;
        if (currentKnown && currentDate.HasValue && !currentInstant.HasValue)
            quality.Add("deadline_utc_unverifiable");

        return (new(originalKnown ? originalDate : null, originalInstant,
                currentKnown ? currentDate : null, currentInstant,
                originalKnown ? originalDate.HasValue : null, currentKnown ? currentDate.HasValue : null,
                incomplete ? null : count, incomplete ? null : last,
                originalInstant is DateTime first && currentInstant is DateTime active ? Seconds(first, active) : null,
                currentInstant is DateTime deadline ? Seconds(prediction, deadline) : null,
                currentInstant is DateTime dueAt ? prediction > dueAt : null),
            Availability(originalKnown, originalDate, originalInstant), Availability(currentKnown, currentDate, currentInstant));
    }

    private static bool ReadDate(PrefixEvent e, string property, out DateOnly? date)
    {
        date = null;
        if (!e.Payload.TryGetProperty(property, out var value)) return false;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (value.ValueKind != JsonValueKind.String || !DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        date = parsed;
        return true;
    }

    internal static decimal Seconds(DateTime from, DateTime to) => (to - from).Ticks / (decimal)TimeSpan.TicksPerSecond;

    private static string Availability(bool known, DateOnly? date, DateTime? instant) =>
        !known ? "unknown" : date == null ? "no_deadline" : instant == null ? "calendar_date_only" : "utc_instant";
}
