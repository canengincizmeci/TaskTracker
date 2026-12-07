using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Localization;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

public sealed class PrivacyManager(TaskTrackerDbContext db) : IPrivacyService
{
    public const string PolicyNotFoundMessage = "Policy document was not found.";
    public const string PolicyAcknowledgedMessage = "Policy acknowledgment recorded.";
    public const string PolicyAlreadyAcknowledgedMessage = "This policy version has already been acknowledged.";

    private static readonly AcknowledgePolicyDtoValidator AcknowledgeValidator = new();

    public async Task<IDataResult<PrivacyOverviewDto>> GetOverviewAsync(int userId, CancellationToken cancellationToken = default)
    {
        var acknowledgments = await db.UserPolicyAcknowledgments
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.AcknowledgedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        var consentsResult = await GetConsentsAsync(userId, cancellationToken);
        var consents = consentsResult.Data;

        var pendingPolicies = new List<string>();
        if (!acknowledgments.Any(x => x.PolicyType == UserPolicyAcknowledgment.PolicyTermsOfService && x.PolicyVersion == UserPolicyAcknowledgment.CurrentTermsVersion))
            pendingPolicies.Add(UserPolicyAcknowledgment.PolicyTermsOfService);
        if (!acknowledgments.Any(x => x.PolicyType == UserPolicyAcknowledgment.PolicyPrivacyNotice && x.PolicyVersion == UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion))
            pendingPolicies.Add(UserPolicyAcknowledgment.PolicyPrivacyNotice);

        var activeOwnedCount = consents.OwnedTasks.Count(x => x.CurrentStatus == "granted");
        var activeCollabCount = consents.CollaborativeTasks.Count(x => x.CurrentStatus == "granted");
        var activeParticipationCount = consents.ParticipationPeriods.Count(x => x.Status == "active_granted");
        var awaitingParticipationCount = consents.ParticipationPeriods.Count(x => x.Status == "awaiting_consent");
        var withdrawnCount =
            consents.OwnedTasks.Count(x => x.CurrentStatus == "withdrawn") +
            consents.CollaborativeTasks.Count(x => x.CurrentStatus == "withdrawn") +
            consents.ParticipationPeriods.Count(x => x.Status is "active_withdrawn" or "historical_withdrawn");

        var historyPage = await GetConsentHistoryAsync(userId, 1, 1, cancellationToken);

        var overview = new PrivacyOverviewDto(
            UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion,
            UserPolicyAcknowledgment.CurrentTermsVersion,
            UserPolicyAcknowledgment.CurrentMlPolicyVersion,
            acknowledgments.FirstOrDefault()?.AcknowledgedAtUtc,
            pendingPolicies.Count > 0,
            pendingPolicies,
            new PrivacyMlConsentSummaryDto(
                activeOwnedCount,
                activeCollabCount,
                activeParticipationCount,
                awaitingParticipationCount,
                withdrawnCount,
                activeOwnedCount + activeCollabCount + activeParticipationCount > 0),
            historyPage.Data.Items.FirstOrDefault());

        return new SuccessDataResult<PrivacyOverviewDto>(overview);
    }

    public async Task<IDataResult<PrivacyConsentOverviewDto>> GetConsentsAsync(int userId, CancellationToken cancellationToken = default)
    {
        var activeMemberships = await db.WorkspaceMembers
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.RemovedAt == null)
            .ToDictionaryAsync(x => x.WorkspaceId, cancellationToken);

        var ownedTasks = await db.TaskRequests
            .AsNoTracking()
            .Where(t => t.OwnerId == userId)
            .OrderByDescending(t => t.Id)
            .Select(t => new
            {
                t.Id,
                t.Title,
                t.Version,
                t.WorkspaceId,
                t.MlConsentGranted,
                t.MlConsentGrantedAt,
                t.MlConsentRevokedAt,
                t.MlConsentPolicyVersion
            })
            .ToListAsync(cancellationToken);

        var ownedItems = ownedTasks.Select(t =>
        {
            WorkspaceMember? membership = null;
            var hasWorkspaceAccess = t.WorkspaceId is null || activeMemberships.TryGetValue(t.WorkspaceId.Value, out membership);
            var epochValid = t.WorkspaceId is null || (membership is not null && (!t.MlConsentGrantedAt.HasValue || t.MlConsentGrantedAt.Value >= membership.JoinedAt));
            var isGranted = t.MlConsentGranted &&
                            t.MlConsentPolicyVersion == TaskMlConsentEvent.CurrentPolicyVersion &&
                            epochValid;
            var status = isGranted
                ? "granted"
                : t.MlConsentRevokedAt.HasValue
                    ? "withdrawn"
                    : "not_granted";

            var lastChanged = new[] { t.MlConsentGrantedAt, t.MlConsentRevokedAt }
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .DefaultIfEmpty()
                .Max();

            return new PrivacyTaskConsentItemDto(
                t.Id,
                t.Title,
                t.Version,
                status,
                t.MlConsentPolicyVersion,
                TaskMlConsentEvent.CurrentPolicyVersion,
                lastChanged == default ? null : lastChanged,
                !isGranted && hasWorkspaceAccess,
                isGranted && hasWorkspaceAccess,
                !hasWorkspaceAccess);
        }).ToArray();

        // Collaborative tasks: active shares + active workspace memberships on non-owned tasks + any task where user has collaborative consent events
        var shares = await db.TaskShares
            .AsNoTracking()
            .Include(s => s.TaskRequest)
            .Where(s => s.SharedWithUserId == userId)
            .ToListAsync(cancellationToken);

        var workspaceIds = activeMemberships.Keys.ToArray();
        var workspaceTasks = workspaceIds.Length == 0
            ? []
            : await db.TaskRequests
                .AsNoTracking()
                .Where(t => t.WorkspaceId.HasValue && workspaceIds.Contains(t.WorkspaceId.Value) && t.OwnerId != userId)
                .Select(t => new { t.Id, t.Title, t.Version, t.WorkspaceId })
                .ToListAsync(cancellationToken);

        var collabEvents = await db.TaskCollaborativeMlConsentEvents
            .AsNoTracking()
            .Where(e => e.ActorUserId == userId)
            .OrderBy(e => e.OccurredAtUtc)
            .ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var workingEpochs = await db.TaskWorkingAccessEpochs
            .AsNoTracking()
            .Where(e => e.UserId == userId)
            .OrderBy(e => e.EpochSequence)
            .ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var collabEventsByTask = collabEvents
            .GroupBy(e => e.TaskRequestId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var epochsByTask = workingEpochs
            .GroupBy(e => e.TaskRequestId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var collabTaskMap = new Dictionary<int, (string Title, long Version, string AccessLevel, bool HasActiveAccess, DateTime AccessStartedAtUtc)>();

        foreach (var share in shares.OrderByDescending(s => s.Id))
        {
            if (collabTaskMap.ContainsKey(share.TaskRequestId))
                continue;
            collabTaskMap[share.TaskRequestId] = (
                share.TaskRequest.Title,
                share.TaskRequest.Version,
                share.Permission.ToString(),
                true,
                share.SharedAt ?? share.TaskRequest.CreatedAt);
        }

        foreach (var wt in workspaceTasks)
        {
            if (collabTaskMap.ContainsKey(wt.Id))
                continue;
            var membership = activeMemberships[wt.WorkspaceId!.Value];
            collabTaskMap[wt.Id] = (wt.Title, wt.Version, membership.Role.ToString(), true, membership.JoinedAt);
        }

        var missingEventTaskIds = collabEventsByTask.Keys.Where(id => !collabTaskMap.ContainsKey(id)).ToArray();
        if (missingEventTaskIds.Length > 0)
        {
            var extraTasks = await db.TaskRequests
                .AsNoTracking()
                .Where(t => missingEventTaskIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Title, t.Version })
                .ToListAsync(cancellationToken);

            foreach (var et in extraTasks)
            {
                var latestEpoch = epochsByTask.GetValueOrDefault(et.Id)?.LastOrDefault();
                collabTaskMap[et.Id] = (
                    et.Title,
                    et.Version,
                    "Historical",
                    false,
                    latestEpoch?.AccessStartedAtUtc ?? collabEventsByTask[et.Id].Last().AccessStartedAtUtc);
            }
        }

        var collaborativeItems = collabTaskMap
            .OrderByDescending(kvp => kvp.Key)
            .Select(kvp =>
            {
                var taskId = kvp.Key;
                var info = kvp.Value;
                var latestEvent = collabEventsByTask.GetValueOrDefault(taskId)?.LastOrDefault();
                var latestEpoch = epochsByTask.GetValueOrDefault(taskId)?.LastOrDefault();
                var closedEpoch = latestEpoch is { AccessEndedAtUtc: not null };

                var isGranted = latestEvent is { Granted: true, PolicyVersion: TaskCollaborativeMlConsentEvent.CurrentPolicyVersion } &&
                                !closedEpoch &&
                                (info.HasActiveAccess && latestEvent.AccessStartedAtUtc >= info.AccessStartedAtUtc);

                var status = isGranted
                    ? "granted"
                    : latestEvent is { Granted: false }
                        ? "withdrawn"
                        : "not_granted";

                return new PrivacyCollaborativeConsentItemDto(
                    taskId,
                    info.Title,
                    info.Version,
                    info.AccessLevel,
                    status,
                    latestEvent?.PolicyVersion,
                    TaskCollaborativeMlConsentEvent.CurrentPolicyVersion,
                    info.AccessStartedAtUtc,
                    latestEvent?.OccurredAtUtc,
                    info.HasActiveAccess && !isGranted,
                    isGranted,
                    !info.HasActiveAccess);
            })
            .ToArray();

        // Subtask participation periods for this user
        var assignments = await db.SubTaskAssignments
            .AsNoTracking()
            .Include(a => a.SubTask)
                .ThenInclude(st => st.TaskRequest)
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.Id)
            .ToListAsync(cancellationToken);

        var participationEvents = await db.SubTaskParticipationConsentEvents
            .AsNoTracking()
            .Where(e => e.ActorUserId == userId)
            .OrderBy(e => e.OccurredAtUtc)
            .ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);

        var participationEventsByAssignment = participationEvents
            .GroupBy(e => e.SubTaskAssignmentId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var activeShareTaskIds = shares.Select(s => s.TaskRequestId).ToHashSet();

        var participationItems = assignments.Select(period =>
        {
            var task = period.SubTask.TaskRequest;
            var isActivePeriod = period.RemovedAtUtc is null;
            var hasTaskAccess = task.OwnerId == userId ||
                                (task.WorkspaceId.HasValue && activeMemberships.ContainsKey(task.WorkspaceId.Value)) ||
                                activeShareTaskIds.Contains(task.Id);
            var latestEpoch = epochsByTask.GetValueOrDefault(task.Id)?.LastOrDefault();
            var closedEpoch = latestEpoch is { AccessEndedAtUtc: not null };

            var ordered = participationEventsByAssignment.GetValueOrDefault(period.Id) ?? [];
            var latest = ordered.LastOrDefault();
            var isGranted = latest is { Granted: true, PolicyVersion: SubTaskParticipationConsentEvent.CurrentPolicyVersion } &&
                            !closedEpoch;

            var status = isActivePeriod
                ? (isGranted ? "active_granted" : latest is { Granted: false } ? "active_withdrawn" : "awaiting_consent")
                : (isGranted ? "historical_granted" : latest is { Granted: false } ? "historical_withdrawn" : "historical_not_granted");

            var canGrant = isActivePeriod && hasTaskAccess && !closedEpoch && !isGranted;
            var canWithdraw = isGranted && ((isActivePeriod && hasTaskAccess) || (!isActivePeriod && ordered.Count > 0));
            var eligible = isGranted && isActivePeriod && hasTaskAccess && !closedEpoch;

            return new PrivacyParticipationConsentItemDto(
                task.Id,
                task.Title,
                period.SubTaskId,
                period.SubTask.Title,
                period.SubTask.Version,
                period.Id,
                status,
                period.AssignedAtUtc,
                period.RemovedAtUtc,
                latest?.PolicyVersion,
                SubTaskParticipationConsentEvent.CurrentPolicyVersion,
                latest?.OccurredAtUtc,
                canGrant,
                canWithdraw,
                eligible);
        }).ToArray();

        return new SuccessDataResult<PrivacyConsentOverviewDto>(
            new PrivacyConsentOverviewDto(ownedItems, collaborativeItems, participationItems));
    }

    public async Task<IDataResult<PrivacyConsentHistoryPageDto>> GetConsentHistoryAsync(
        int userId,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var normalizedPage = Math.Max(1, page);
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);

        var items = new List<PrivacyConsentHistoryItemDto>();

        var policyAcks = await db.UserPolicyAcknowledgments
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var ack in policyAcks)
        {
            items.Add(new PrivacyConsentHistoryItemDto(
                $"policy-ack:{ack.Id}",
                "policy_acknowledged",
                "account",
                "acknowledged",
                ack.PolicyVersion,
                ack.AcknowledgedAtUtc,
                null,
                null,
                null,
                null,
                null,
                $"{ack.PolicyType} ({ack.Source})"));
        }

        var taskMlEvents = await db.TaskMlConsentEvents
            .AsNoTracking()
            .Include(e => e.TaskRequest)
            .Where(e => e.ActorUserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var ev in taskMlEvents)
        {
            items.Add(new PrivacyConsentHistoryItemDto(
                $"task-ml:{ev.Id}",
                ev.Granted ? "ml_consent_granted" : "ml_consent_withdrawn",
                "task",
                ev.Granted ? "granted" : "withdrawn",
                ev.PolicyVersion,
                ev.OccurredAtUtc,
                ev.TaskRequestId,
                ev.TaskRequest.Title,
                null,
                null,
                null,
                ev.TaskRequest.Title));
        }

        var collabEvents = await db.TaskCollaborativeMlConsentEvents
            .AsNoTracking()
            .Include(e => e.TaskRequest)
            .Where(e => e.ActorUserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var ev in collabEvents)
        {
            items.Add(new PrivacyConsentHistoryItemDto(
                $"collab-ml:{ev.Id}",
                ev.Granted ? "collaborative_consent_granted" : "collaborative_consent_withdrawn",
                "collaborative_task",
                ev.Granted ? "granted" : "withdrawn",
                ev.PolicyVersion,
                ev.OccurredAtUtc,
                ev.TaskRequestId,
                ev.TaskRequest.Title,
                null,
                null,
                null,
                ev.TaskRequest.Title));
        }

        var participationEvents = await db.SubTaskParticipationConsentEvents
            .AsNoTracking()
            .Include(e => e.TaskRequest)
            .Include(e => e.SubTask)
            .Where(e => e.ActorUserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var ev in participationEvents)
        {
            items.Add(new PrivacyConsentHistoryItemDto(
                $"participation-ml:{ev.Id}",
                ev.Granted ? "participation_consent_granted" : "participation_consent_withdrawn",
                "subtask_participation",
                ev.Granted ? "granted" : "withdrawn",
                ev.PolicyVersion,
                ev.OccurredAtUtc,
                ev.TaskRequestId,
                ev.TaskRequest.Title,
                ev.SubTaskId,
                ev.SubTask.Title,
                ev.SubTaskAssignmentId,
                ev.SubTask.Title));
        }

        var assignments = await db.SubTaskAssignments
            .AsNoTracking()
            .Include(a => a.SubTask)
                .ThenInclude(st => st.TaskRequest)
            .Where(a => a.UserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var assignment in assignments)
        {
            if (assignment.AssignedAtUtc is DateTime assignedAt)
            {
                items.Add(new PrivacyConsentHistoryItemDto(
                    $"assignment-start:{assignment.Id}",
                    "participation_period_created",
                    "subtask_participation",
                    "active",
                    null,
                    assignedAt,
                    assignment.SubTask.TaskRequestId,
                    assignment.SubTask.TaskRequest.Title,
                    assignment.SubTaskId,
                    assignment.SubTask.Title,
                    assignment.Id,
                    assignment.SubTask.Title));
            }

            if (assignment.RemovedAtUtc is DateTime removedAt)
            {
                items.Add(new PrivacyConsentHistoryItemDto(
                    $"assignment-end:{assignment.Id}",
                    "participation_period_ended",
                    "subtask_participation",
                    "ended",
                    null,
                    removedAt,
                    assignment.SubTask.TaskRequestId,
                    assignment.SubTask.TaskRequest.Title,
                    assignment.SubTaskId,
                    assignment.SubTask.Title,
                    assignment.Id,
                    assignment.SubTask.Title));
            }
        }

        var epochs = await db.TaskWorkingAccessEpochs
            .AsNoTracking()
            .Include(e => e.TaskRequest)
            .Where(e => e.UserId == userId)
            .ToListAsync(cancellationToken);

        foreach (var epoch in epochs)
        {
            items.Add(new PrivacyConsentHistoryItemDto(
                $"working-epoch-open:{epoch.Id}",
                "working_access_epoch_opened",
                "working_access",
                "active",
                null,
                epoch.AccessStartedAtUtc,
                epoch.TaskRequestId,
                epoch.TaskRequest.Title,
                null,
                null,
                null,
                $"Epoch #{epoch.EpochSequence.ToString(CultureInfo.InvariantCulture)} ({epoch.TransitionType})"));

            if (epoch.AccessEndedAtUtc is DateTime endedAt)
            {
                items.Add(new PrivacyConsentHistoryItemDto(
                    $"working-epoch-close:{epoch.Id}",
                    "working_access_epoch_closed",
                    "working_access",
                    "ended",
                    null,
                    endedAt,
                    epoch.TaskRequestId,
                    epoch.TaskRequest.Title,
                    null,
                    null,
                    null,
                    $"Epoch #{epoch.EpochSequence.ToString(CultureInfo.InvariantCulture)} ({epoch.SourceTransitionType ?? epoch.TransitionType})"));
            }
        }

        var ordered = items
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.EventId, StringComparer.Ordinal)
            .ToArray();

        var totalCount = ordered.Length;
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)normalizedPageSize);
        var pageItems = ordered
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToArray();

        return new SuccessDataResult<PrivacyConsentHistoryPageDto>(
            new PrivacyConsentHistoryPageDto(normalizedPage, normalizedPageSize, totalCount, totalPages, pageItems));
    }

    public async Task<IDataResult<IReadOnlyList<PrivacyPolicyDocumentDto>>> GetPoliciesAsync(
        int userId,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        var acknowledgments = await db.UserPolicyAcknowledgments
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .ToListAsync(cancellationToken);

        var documents = PrivacyPolicyCatalog.BuildDocuments(acknowledgments, language);
        return new SuccessDataResult<IReadOnlyList<PrivacyPolicyDocumentDto>>(documents);
    }

    public async Task<IDataResult<PrivacyPolicyDocumentDto>> GetPolicyAsync(
        int userId,
        string policyType,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        var acknowledgments = await db.UserPolicyAcknowledgments
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.PolicyType == policyType)
            .ToListAsync(cancellationToken);

        var isTurkish = ApplicationLanguage.Normalize(language) == ApplicationLanguage.Turkish;
        var document = PrivacyPolicyCatalog.BuildDocument(policyType, acknowledgments, isTurkish);
        if (document is null)
            return new ErrorDataResult<PrivacyPolicyDocumentDto>(PolicyNotFoundMessage);

        return new SuccessDataResult<PrivacyPolicyDocumentDto>(document);
    }

    public Task<IDataResult<IReadOnlyList<PrivacyDataProcessingCategoryDto>>> GetDataProcessingCategoriesAsync(
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        var categories = PrivacyPolicyCatalog.BuildDataProcessingCategories(language);
        return Task.FromResult<IDataResult<IReadOnlyList<PrivacyDataProcessingCategoryDto>>>(
            new SuccessDataResult<IReadOnlyList<PrivacyDataProcessingCategoryDto>>(categories));
    }

    public async Task<IDataResult<PolicyAcknowledgmentResultDto>> AcknowledgePolicyAsync(
        int userId,
        AcknowledgePolicyDto dto,
        CancellationToken cancellationToken = default)
    {
        var validation = await AcknowledgeValidator.ValidateAsync(dto, cancellationToken);
        if (!validation.IsValid)
            return new ErrorDataResult<PolicyAcknowledgmentResultDto>(validation.Errors[0].ErrorMessage);

        var policyType = dto.PolicyType.Trim();
        var policyVersion = dto.PolicyVersion.Trim();

        var existing = await db.UserPolicyAcknowledgments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.UserId == userId && x.PolicyType == policyType && x.PolicyVersion == policyVersion,
                cancellationToken);

        if (existing is not null)
        {
            return new SuccessDataResult<PolicyAcknowledgmentResultDto>(
                new PolicyAcknowledgmentResultDto(
                    existing.PolicyType,
                    existing.PolicyVersion,
                    existing.AcknowledgedAtUtc,
                    existing.Source,
                    true),
                PolicyAlreadyAcknowledgedMessage);
        }

        var record = new UserPolicyAcknowledgment
        {
            UserId = userId,
            PolicyType = policyType,
            PolicyVersion = policyVersion,
            AcknowledgedAtUtc = DateTime.UtcNow,
            Source = UserPolicyAcknowledgment.SourcePrivacyCenter
        };

        await db.UserPolicyAcknowledgments.AddAsync(record, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(record).State = EntityState.Detached;
            var concurrent = await db.UserPolicyAcknowledgments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.UserId == userId && x.PolicyType == policyType && x.PolicyVersion == policyVersion,
                    cancellationToken);

            if (concurrent is not null)
            {
                return new SuccessDataResult<PolicyAcknowledgmentResultDto>(
                    new PolicyAcknowledgmentResultDto(
                        concurrent.PolicyType,
                        concurrent.PolicyVersion,
                        concurrent.AcknowledgedAtUtc,
                        concurrent.Source,
                        true),
                    PolicyAlreadyAcknowledgedMessage);
            }

            throw;
        }

        return new SuccessDataResult<PolicyAcknowledgmentResultDto>(
            new PolicyAcknowledgmentResultDto(
                record.PolicyType,
                record.PolicyVersion,
                record.AcknowledgedAtUtc,
                record.Source,
                false),
            PolicyAcknowledgedMessage);
    }
}
