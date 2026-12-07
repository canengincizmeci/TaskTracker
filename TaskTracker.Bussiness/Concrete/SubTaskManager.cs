using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.DataAccess.Abstract;
using TaskTracker.Entities.DTOs;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Bussiness.Concrete;

public class SubTaskManager(IUnitOfWork unitOfWork, ISubTaskDal subTasks, ITaskShareDal shares,
    IWorkspaceDal workspaces, ITaskCollaborationService collaboration, INotificationService notifications,
    ILogger<SubTaskManager> logger, IProductAnalyticsService? productAnalytics = null) : ISubTaskService
{
    private const string ConcurrentChange = "The subtask changed. Refresh and retry.";
    private const string LockedParent = "The parent task is locked for subtask changes.";
    private const string InvalidState = "The subtask is in a state that does not allow this action.";
    private const string InvalidId = "Resource identifiers must be positive.";
    private const string ParticipationPolicyChanged = "The participation ML consent policy changed. Refresh and review it before giving consent.";
    private const string ActiveAssignmentRequired = "Participation consent can only be granted for an active assignment period.";
    private const string ParticipationConsentVersionRequired = "A participation consent decision and a valid subtask version are required.";

    public async Task<IDataResult<SubTaskDto>> CreateAsync(int taskId, CreateSubTaskDto dto, int userId)
    {
        var validation = SubTaskValidators.Details.Validate(dto);
        if (!validation.IsValid) return new InputValidationResult<SubTaskDto>(validation);
        if (DueDateIsPast(dto)) return new ErrorDataResult<SubTaskDto>("Due date must be today or later.");
        var participants = dto.AssigneeUserIds ?? (dto.AssigneeUserId.HasValue ? [dto.AssigneeUserId.Value] : []);
        if (dto.AssigneeUserIds is not null && dto.AssigneeUserId.HasValue || !InputValidators.ValidParticipantIds(participants))
        {
            validation.Errors.Add(new(dto.AssigneeUserId.HasValue && dto.AssigneeUserIds is null
                ? nameof(dto.AssigneeUserId) : nameof(dto.AssigneeUserIds), "") { ErrorCode = "invalid_value" });
            return new InputValidationResult<SubTaskDto>(validation, "Choose up to 20 distinct users using one assignment field.");
        }

        var result = await WriteAsync<SubTaskDto>(taskId, userId, async parent =>
        {
            if (parent.OwnerId != userId)
                return (new ErrorDataResult<SubTaskDto>(Messages.AuthorizationDenied), false);
            if (IsParentLocked(parent))
                return (new ConflictDataResult<SubTaskDto>(LockedParent), false);
            if (!await EligibleParticipantsAsync(parent, participants))
                return (new ConflictDataResult<SubTaskDto>("The selected user is ineligible for subtask responsibility."), false);
            var subTask = new SubTask
            {
                TaskRequestId = parent.Id, CreatedByUserId = userId,
                Title = dto.Title.Trim(), Description = dto.Description.Trim(), Priority = dto.Priority,
                DueDate = dto.DueDate
            };
            await unitOfWork.GetRepository<SubTask>().AddAsync(subTask);
            await RecordAsync(subTask, userId, TaskActivityType.TaskCreated);
            await SubTaskActivityWriter.SetParticipantsAsync(unitOfWork, subTask, userId, participants, "", capturePlanning: false);
            await EnsureWorkspaceMemberEpochsAsync(parent, participants, subTask.CreatedAt);
            await unitOfWork.GetRepository<SubTaskPlanningSnapshot>().AddAsync(new SubTaskPlanningSnapshot
            {
                SubTask = subTask, TaskRequestId = parent.Id, CreatedByUserId = userId,
                CreatedAtUtc = subTask.CreatedAt, InitialUtcOffsetMinutes = dto.UtcOffsetMinutes,
                InitialPlan = SubTaskPlan.Capture(subTask)
            });
            await unitOfWork.SaveChangesAsync();
            return (new SuccessDataResult<SubTaskDto>(await subTasks.GetDetailAsync(taskId, subTask.Id, userId)), true);
        });
        if (result.Success)
        {
            await NotifyMembershipAsync(result.Data, userId, [], participants);
            if (productAnalytics is not null)
            {
                await productAnalytics.EmitAuthoritativeAsync(
                    "subtask_created",
                    userId,
                    null,
                    new Dictionary<string, string?>
                    {
                        ["taskId"] = taskId.ToString(),
                        ["subTaskId"] = result.Data.Id.ToString()
                    });
            }
        }
        return result;
    }

    public Task<IDataResult<List<SubTaskDto>>> ListAsync(int taskId, int userId) =>
        ReadAsync(taskId, null, userId, () => subTasks.ListAsync(taskId, userId));

    public async Task<IDataResult<List<AssignedSubTaskDto>>> ListAssignedAsync(int userId) =>
        new SuccessDataResult<List<AssignedSubTaskDto>>(await subTasks.ListAssignedAsync(userId));

    public Task<IDataResult<SubTaskDto>> GetAsync(int taskId, int subTaskId, int userId) =>
        ReadAsync(taskId, subTaskId, userId, () => subTasks.GetDetailAsync(taskId, subTaskId, userId));

    public Task<IDataResult<List<SubTaskSubmissionDto>>> GetSubmissionHistoryAsync(int taskId, int subTaskId, int userId) =>
        ReadAsync(taskId, subTaskId, userId, () => subTasks.GetSubmissionsAsync(taskId, subTaskId));

    public Task<IDataResult<List<SubTaskActivityDto>>> GetActivityHistoryAsync(int taskId, int subTaskId, int userId) =>
        ReadAsync(taskId, subTaskId, userId, () => subTasks.GetActivitiesAsync(taskId, subTaskId));

    public async Task<IDataResult<SubTaskParticipationConsentDto>> GetParticipationConsentAsync(int taskId, int subTaskId,
        int userId, int? assignmentId = null)
    {
        if (taskId <= 0 || subTaskId <= 0 || (assignmentId.HasValue && assignmentId.Value <= 0))
            return new ErrorDataResult<SubTaskParticipationConsentDto>(InvalidId);

        await using var transaction = await unitOfWork.BeginTransactionAsync();
        await LockScopeAsync(taskId);
        var parent = await subTasks.GetActiveParentAsync(taskId);
        if (parent is null || !await collaboration.CanAccessAsync(taskId, userId))
            return new ErrorDataResult<SubTaskParticipationConsentDto>(Messages.DataNotFound);
        await subTasks.LockSubTaskForReadAsync(taskId, subTaskId);
        var subTask = await subTasks.GetActiveAsync(taskId, subTaskId);
        if (subTask is null)
            return new ErrorDataResult<SubTaskParticipationConsentDto>(Messages.DataNotFound);

        var assignment = ResolveParticipantAssignmentForRead(subTask, userId, assignmentId, out var unauthorized);
        if (unauthorized)
            return new ErrorDataResult<SubTaskParticipationConsentDto>(Messages.AuthorizationDenied);
        if (assignment is null)
        {
            await transaction.CommitAsync();
            return new SuccessDataResult<SubTaskParticipationConsentDto>(new SubTaskParticipationConsentDto(
                subTaskId, null, false, false, null, null, null,
                SubTaskParticipationConsentEvent.CurrentPolicyVersion, null, subTask.Version));
        }

        var dto = await BuildParticipationConsentDtoAsync(parent, subTask, assignment, userId);
        await transaction.CommitAsync();
        return new SuccessDataResult<SubTaskParticipationConsentDto>(dto);
    }

    public Task<IDataResult<SubTaskParticipationConsentDto>> UpdateParticipationConsentAsync(int taskId, int subTaskId,
        UpdateSubTaskParticipationConsentDto dto, int userId)
    {
        if (subTaskId <= 0) return Invalid<SubTaskParticipationConsentDto>(InvalidId);
        var validation = SubTaskValidators.ParticipationConsent.Validate(dto);
        if (!validation.IsValid) return Invalid<SubTaskParticipationConsentDto>(validation);

        var granted = dto.Granted!.Value;
        if (granted && dto.PolicyVersion != SubTaskParticipationConsentEvent.CurrentPolicyVersion)
            return Task.FromResult<IDataResult<SubTaskParticipationConsentDto>>(
                new ConflictDataResult<SubTaskParticipationConsentDto>(ParticipationPolicyChanged));

        return WriteAsync<SubTaskParticipationConsentDto>(taskId, userId, async parent =>
        {
            await subTasks.LockSubTaskForWriteAsync(taskId, subTaskId);
            var subTask = await subTasks.GetActiveAsync(taskId, subTaskId);
            if (subTask is null)
                return (new ErrorDataResult<SubTaskParticipationConsentDto>(Messages.DataNotFound), false);

            var assignment = await ResolveParticipantAssignmentForWriteAsync(subTask, userId, dto.AssignmentId, granted);
            if (assignment.Denied)
                return (new ErrorDataResult<SubTaskParticipationConsentDto>(Messages.AuthorizationDenied), false);
            if (assignment.ConflictMessage is not null)
                return (new ConflictDataResult<SubTaskParticipationConsentDto>(assignment.ConflictMessage), false);

            var target = assignment.Record!;
            var isActivePeriod = target.RemovedAtUtc is null;
            var eligible = isActivePeriod && await IsEligibleAsync(parent, userId);
            var openEpoch = await WorkingAccessEpochWriter.LatestOpenAsync(unitOfWork, taskId, userId);

            if (granted)
            {
                if (!isActivePeriod || !eligible || (await HasClosedWorkingEpochAsync(taskId, userId)))
                    return (new ConflictDataResult<SubTaskParticipationConsentDto>(ActiveAssignmentRequired), false);
                if (dto.Version is null)
                    return (new ErrorDataResult<SubTaskParticipationConsentDto>(ParticipationConsentVersionRequired), false);
                if (subTask.Version != dto.Version)
                    return (new ConflictDataResult<SubTaskParticipationConsentDto>(ConcurrentChange), false);
            }
            else if (isActivePeriod && eligible)
            {
                if (dto.Version is null)
                    return (new ErrorDataResult<SubTaskParticipationConsentDto>(ParticipationConsentVersionRequired), false);
                if (subTask.Version != dto.Version)
                    return (new ConflictDataResult<SubTaskParticipationConsentDto>(ConcurrentChange), false);
            }
            else
            {
                var everConsented = await unitOfWork.GetRepository<SubTaskParticipationConsentEvent>()
                    .AnyAsync(x => x.SubTaskAssignmentId == target.Id && x.ActorUserId == userId);
                if (!everConsented)
                    return (new ErrorDataResult<SubTaskParticipationConsentDto>(Messages.AuthorizationDenied), false);
            }

            var latest = await unitOfWork.GetRepository<SubTaskParticipationConsentEvent>().GetAsync(
                x => x.SubTaskAssignmentId == target.Id && x.ActorUserId == userId,
                q => q.AsNoTracking().OrderByDescending(x => x.Id));

            var sameDecision = latest is not null && latest.Granted == granted &&
                (!granted || (latest.PolicyVersion == SubTaskParticipationConsentEvent.CurrentPolicyVersion &&
                              latest.WorkingAccessEpochId == openEpoch?.Id));
            if (sameDecision)
                return (new SuccessDataResult<SubTaskParticipationConsentDto>(
                    await BuildParticipationConsentDtoAsync(parent, subTask, target, userId)), false);

            await unitOfWork.GetRepository<SubTaskParticipationConsentEvent>().AddAsync(new SubTaskParticipationConsentEvent
            {
                TaskRequestId = parent.Id,
                SubTaskId = subTask.Id,
                SubTaskAssignmentId = target.Id,
                ActorUserId = userId,
                WorkingAccessEpochId = openEpoch?.Id,
                Granted = granted,
                EventType = granted
                    ? SubTaskParticipationConsentEvent.EventGranted
                    : SubTaskParticipationConsentEvent.EventRevoked,
                PolicyVersion = granted
                    ? SubTaskParticipationConsentEvent.CurrentPolicyVersion
                    : (latest?.PolicyVersion ?? SubTaskParticipationConsentEvent.CurrentPolicyVersion),
                OccurredAtUtc = DateTime.UtcNow
            });

            subTasks.TouchSubTask(subTask);
            await unitOfWork.SaveChangesAsync();
            return (new SuccessDataResult<SubTaskParticipationConsentDto>(
                await BuildParticipationConsentDtoAsync(parent, subTask, target, userId)), true);
        });
    }

    private async Task<bool> HasClosedWorkingEpochAsync(int taskId, int userId)
    {
        if (!await subTasks.HasWorkingAccessEpochSchemaAsync())
            return false;
        var latest = await WorkingAccessEpochWriter.LatestAsync(unitOfWork, taskId, userId);
        return latest is { AccessEndedAtUtc: not null };
    }

    private async Task EnsureWorkspaceMemberEpochsAsync(TaskRequest parent, IReadOnlyList<int> participants, DateTime occurredAtUtc)
    {
        if (!parent.WorkspaceId.HasValue || participants.Count == 0)
            return;
        foreach (var participantId in participants.Distinct())
        {
            if (participantId == parent.OwnerId) continue;
            var latest = await WorkingAccessEpochWriter.LatestAsync(unitOfWork, parent.Id, participantId);
            if (latest is null || latest.AccessEndedAtUtc is not null)
            {
                var membership = await workspaces.GetActiveMembershipAsync(parent.WorkspaceId.Value, participantId);
                if (membership is not null)
                {
                    var epochStartUtc = latest is null && membership.JoinedAt <= occurredAtUtc
                        ? membership.JoinedAt
                        : occurredAtUtc;
                    await WorkingAccessEpochWriter.RecordTransitionAsync(unitOfWork, subTasks, parent, participantId,
                        TaskWorkingAccessEpoch.WorkspaceJoined, epochStartUtc, closesEpoch: false,
                        "WorkspaceMembers", membership.Id);
                }
            }
        }
    }

    private static SubTaskAssignment? ResolveParticipantAssignmentForRead(SubTask subTask, int userId,
        int? assignmentId, out bool unauthorized)
    {
        unauthorized = false;
        if (assignmentId.HasValue)
        {
            var explicitMatch = subTask.Assignments.SingleOrDefault(x => x.Id == assignmentId.Value);
            if (explicitMatch is null) return null;
            if (explicitMatch.UserId != userId)
            {
                unauthorized = true;
                return null;
            }
            return explicitMatch;
        }

        return subTask.Assignments
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.RemovedAtUtc is null)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();
    }

    private async Task<(SubTaskAssignment? Record, bool Denied, string? ConflictMessage)> ResolveParticipantAssignmentForWriteAsync(
        SubTask subTask, int userId, int? assignmentId, bool granted)
    {
        if (assignmentId.HasValue)
        {
            var explicitMatch = subTask.Assignments.SingleOrDefault(x => x.Id == assignmentId.Value);
            if (explicitMatch is null)
                return (null, false, ActiveAssignmentRequired);
            if (explicitMatch.UserId != userId)
                return (null, true, null);
            return (explicitMatch, false, null);
        }

        var active = subTask.ActiveAssignment(userId);
        if (active is not null)
            return (active, false, null);
        if (granted)
            return (null, false, ActiveAssignmentRequired);

        var closedPeriods = subTask.Assignments
            .Where(x => x.UserId == userId && x.RemovedAtUtc is not null)
            .OrderByDescending(x => x.Id)
            .ToList();
        foreach (var period in closedPeriods)
        {
            if (await unitOfWork.GetRepository<SubTaskParticipationConsentEvent>()
                .AnyAsync(x => x.SubTaskAssignmentId == period.Id && x.ActorUserId == userId))
                return (period, false, null);
        }

        return (null, true, null);
    }

    private async Task<SubTaskParticipationConsentDto> BuildParticipationConsentDtoAsync(TaskRequest parent, SubTask subTask,
        SubTaskAssignment assignment, int userId)
    {
        var allUserEvents = await unitOfWork.GetRepository<SubTaskParticipationConsentEvent>().GetAllAsync(
            x => x.SubTaskId == subTask.Id && x.ActorUserId == userId);
        var eventsByAssignment = allUserEvents
            .OrderBy(x => x.Id)
            .GroupBy(x => x.SubTaskAssignmentId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var closedEpoch = await HasClosedWorkingEpochAsync(parent.Id, userId);
        var userEligible = await IsEligibleAsync(parent, userId);

        SubTaskParticipationConsentHistoryItemDto BuildItem(SubTaskAssignment period)
        {
            var ordered = eventsByAssignment.GetValueOrDefault(period.Id) ?? [];
            var latest = ordered.LastOrDefault();
            var latestGrant = ordered.LastOrDefault(x => x.Granted);
            var latestRevoke = ordered.LastOrDefault(x => !x.Granted);
            var isActive = period.RemovedAtUtc is null;
            var isGranted = latest is { Granted: true, PolicyVersion: SubTaskParticipationConsentEvent.CurrentPolicyVersion } &&
                            !closedEpoch;
            var canWithdraw = isGranted && ((isActive && userEligible) || (!isActive && ordered.Count > 0));
            return new SubTaskParticipationConsentHistoryItemDto(
                period.Id,
                isActive,
                period.AssignedAtUtc,
                period.RemovedAtUtc,
                isGranted,
                latestGrant?.OccurredAtUtc,
                latestRevoke?.OccurredAtUtc,
                latest?.PolicyVersion,
                latest?.WorkingAccessEpochId,
                canWithdraw);
        }

        var currentItem = BuildItem(assignment);
        var history = subTask.Assignments
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.Id)
            .Select(BuildItem)
            .ToList();

        var canGrant = currentItem.IsActivePeriod && userEligible && !closedEpoch && !currentItem.Granted;
        var eligibleForMlCollection = currentItem.Granted && currentItem.IsActivePeriod && userEligible && !closedEpoch;

        return new SubTaskParticipationConsentDto(
            subTask.Id,
            assignment.Id,
            currentItem.IsActivePeriod,
            currentItem.Granted,
            currentItem.GrantedAtUtc,
            currentItem.RevokedAtUtc,
            currentItem.PolicyVersion,
            SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            currentItem.WorkingAccessEpochId,
            subTask.Version)
        {
            CanGrant = canGrant,
            CanWithdraw = currentItem.CanWithdraw,
            EligibleForMlCollection = eligibleForMlCollection,
            AssignedAtUtc = currentItem.AssignedAtUtc,
            RemovedAtUtc = currentItem.RemovedAtUtc,
            History = history
        };
    }

    public Task<IDataResult<SubTaskDto>> UpdateAsync(int taskId, int subTaskId, UpdateSubTaskDto dto, int userId)
    {
        var validation = SubTaskValidators.Details.Validate(dto);
        if (!validation.IsValid) return Invalid<SubTaskDto>(validation);
        return ChangeAsync(taskId, subTaskId, new SubTaskCommandDto { Version = dto.Version }, userId,
            async (_, subTask) =>
            {
                if (!IsEditable(subTask)) return new ConflictResult(InvalidState);
                if (dto.DueDate != subTask.DueDate && DueDateIsPast(dto))
                    return new ErrorResult("Due date must be today or later when changed.");
                var title = dto.Title.Trim();
                var description = dto.Description.Trim();
                if (subTask.Title == title && subTask.Description == description && subTask.Priority == dto.Priority &&
                    subTask.DueDate == dto.DueDate)
                    return new SuccessResult();
                var before = SubTaskPlan.Capture(subTask);
                subTask.Title = title;
                subTask.Description = description;
                subTask.Priority = dto.Priority;
                subTask.DueDate = dto.DueDate;
                await RecordAsync(subTask, userId, TaskActivityType.TaskDetailsUpdated);
                await SubTaskPlanningHistoryWriter.WriteRevisionAsync(unitOfWork, subTask, userId, before);
                return new SuccessResult();
            });
    }

    public async Task<IResult> DeleteAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId) =>
        await ChangeAsync(taskId, subTaskId, dto, userId, ownerOnly: true, async (_, subTask) =>
        {
            subTask.Activity = false;
            subTask.DeletedAt = DateTime.UtcNow;
            subTask.DeletedByUserId = userId;
            await RecordAsync(subTask, userId, TaskActivityType.TaskDeleted);
            return new SuccessResult();
        }, () => Task.FromResult(true));

    public Task<IDataResult<SubTaskDto>> AssignAsync(int taskId, int subTaskId, AssignSubTaskDto dto, int userId)
    {
        var validation = SubTaskValidators.Assignment.Validate(dto);
        return validation.IsValid ? ChangeAssigneeAsync(taskId, subTaskId, dto, userId, dto.AssigneeUserId)
            : Invalid<SubTaskDto>(validation);
    }

    public Task<IDataResult<SubTaskDto>> UnassignAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId) =>
        ChangeAssigneeAsync(taskId, subTaskId, dto, userId, null);

    public Task<IDataResult<SubTaskDto>> SetAssignmentsAsync(int taskId, int subTaskId, SetSubTaskAssignmentsDto dto, int userId)
    {
        var validation = InputValidators.SubTaskAssignments.Validate(dto);
        if (!validation.IsValid) return Invalid<SubTaskDto>(validation,
            "Choose up to 20 distinct users and a removal reason of up to 1000 characters.");
        int[] before = [];
        return ChangeAsync(taskId, subTaskId, dto, userId, async (parent, child) =>
        {
            if (child.Status is TaskStatus.Completed or TaskStatus.Cancelled) return new ConflictResult(InvalidState);
            if (!await EligibleParticipantsAsync(parent, dto.UserIds))
                return new ConflictResult("Choose eligible participants. The owner can only be assigned alone.");
            var active = child.Assignments.Where(x => x.RemovedAtUtc == null).ToArray();
            before = active.Length == 0 && child.AssigneeUserId.HasValue
                ? [child.AssigneeUserId.Value] : active.Select(x => x.UserId).ToArray();
            var reason = dto.RemovalReason?.Trim();
            if (before.Except(dto.UserIds).Any() && string.IsNullOrWhiteSpace(reason))
                return new ErrorResult("Explain why these assignment obligations are being removed.");
            await SubTaskActivityWriter.SetParticipantsAsync(unitOfWork, child, userId, dto.UserIds, reason ?? "");
            await EnsureWorkspaceMemberEpochsAsync(parent, dto.UserIds, DateTime.UtcNow);
            return new SuccessResult();
        }, onCommitted: async item =>
        {
            await NotifyMembershipAsync(item, userId, before, dto.UserIds);
            if (productAnalytics is not null && dto.UserIds.Count > 0)
            {
                await productAnalytics.EmitAuthoritativeAsync(
                    before.Length > 0 ? "subtask_reassigned" : "subtask_assigned",
                    userId,
                    null,
                    new Dictionary<string, string?>
                    {
                        ["taskId"] = taskId.ToString(),
                        ["subTaskId"] = subTaskId.ToString()
                    });
            }
        });
    }

    private Task<IDataResult<SubTaskDto>> ChangeAssigneeAsync(int taskId, int subTaskId, SubTaskCommandDto dto,
        int userId, int? assigneeId)
    {
        int? previous = null;
        return ChangeAsync(taskId, subTaskId, dto, userId, async (parent, subTask) =>
        {
            if (!IsEditable(subTask)) return new ConflictResult(InvalidState);
            if (subTask.AssignmentHasMultipleActiveUsers())
                return new ConflictResult("Use the participant assignment endpoint for this subtask.");
            if (assigneeId.HasValue && !await IsEligibleAsync(parent, assigneeId.Value))
                return new ConflictResult("The selected user is ineligible for subtask responsibility.");
            previous = subTask.AssigneeUserId;
            if (previous == assigneeId) return new SuccessResult();
            var reason = dto.RemovalReason?.Trim();
            if (previous.HasValue && (string.IsNullOrWhiteSpace(reason) || reason.Length > RequestText.RemovalReasonMax || !RequestText.IsStorable(reason)))
                return new ErrorResult("Explain why the assignment is being removed in up to 1000 characters.");
            await SubTaskActivityWriter.SetParticipantsAsync(unitOfWork, subTask, userId,
                assigneeId.HasValue ? [assigneeId.Value] : [], reason ?? "");
            if (assigneeId.HasValue)
                await EnsureWorkspaceMemberEpochsAsync(parent, [assigneeId.Value], DateTime.UtcNow);
            return new SuccessResult();
        }, onCommitted: async item =>
        {
            await NotifyAssignmentAsync(item, userId, previous);
            if (productAnalytics is not null && assigneeId.HasValue)
            {
                await productAnalytics.EmitAuthoritativeAsync(
                    previous.HasValue ? "subtask_reassigned" : "subtask_assigned",
                    userId,
                    null,
                    new Dictionary<string, string?>
                    {
                        ["taskId"] = taskId.ToString(),
                        ["subTaskId"] = subTaskId.ToString()
                    });
            }
        });
    }

    public Task<IDataResult<SubTaskDto>> StartAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId) =>
        ChangeAsync(taskId, subTaskId, dto, userId, async (parent, subTask) =>
        {
            var assignment = subTask.ActiveAssignment(userId);
            if (assignment is null && (subTask.AssigneeUserId ?? parent.OwnerId) != userId || !await IsEligibleAsync(parent, userId))
                return new ErrorResult(Messages.AuthorizationDenied);
            if (assignment is not null)
            {
                if (assignment.Status != TaskStatus.Pending || subTask.Status is TaskStatus.Completed or TaskStatus.Cancelled)
                    return new ConflictResult(InvalidState);
                var previous = subTask.Status;
                subTask.ChangeParticipantStatus(assignment, TaskStatus.InProgress);
                await SubTaskActivityWriter.WriteAsync(unitOfWork, subTask, userId, TaskActivityType.WorkStarted,
                    from: previous, to: subTask.Status, assignment: assignment);
                return new SuccessResult();
            }
            if (subTask.AssignmentHasMultipleActiveUsers()) return new ErrorResult(Messages.AuthorizationDenied);
            if (subTask.Status != TaskStatus.Pending) return new ConflictResult(InvalidState);
            return await TransitionAsync(subTask, userId, TaskStatus.InProgress, TaskActivityType.WorkStarted);
        }, ownerOnly: false);

    public Task<IDataResult<SubTaskDto>> CompleteAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId) =>
        ChangeAsync(taskId, subTaskId, dto, userId, (parent, subTask) =>
        {
            var obligations = subTask.Assignments.Where(x => x.RemovedAtUtc == null && x.UserId != parent.OwnerId);
            if (obligations.Any(x => x.Status != TaskStatus.Completed) ||
                subTask.Assignments.Count == 0 && subTask.AssigneeUserId.HasValue && subTask.AssigneeUserId != parent.OwnerId)
                return Task.FromResult<IResult>(new ConflictResult("Delegated work requires submission and review."));
            if (IsEditable(subTask) && subTask.ActiveAssignment(parent.OwnerId) is { } owner)
                owner.Status = TaskStatus.Completed;
            return IsEditable(subTask)
                ? TransitionAsync(subTask, userId, TaskStatus.Completed, TaskActivityType.TaskCompleted)
                : Task.FromResult<IResult>(new ConflictResult(InvalidState));
        });

    public Task<IDataResult<SubTaskDto>> CancelAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId) =>
        ChangeAsync(taskId, subTaskId, dto, userId, (_, subTask) =>
            subTask.Status is TaskStatus.Pending or TaskStatus.InProgress or TaskStatus.InReview
                ? TransitionAsync(subTask, userId, TaskStatus.Cancelled, TaskActivityType.TaskCancelled)
                : Task.FromResult<IResult>(new ConflictResult(InvalidState)));

    public Task<IDataResult<SubTaskDto>> ReopenAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId) =>
        ChangeAsync(taskId, subTaskId, dto, userId, async (parent, subTask) =>
        {
            if (subTask.Status is not (TaskStatus.Completed or TaskStatus.Cancelled))
                return new ConflictResult(InvalidState);
            if (subTask.Assignments.Count > 0)
            {
                var eligible = new List<int>();
                foreach (var active in subTask.Assignments.Where(x => x.RemovedAtUtc == null))
                    if (await IsEligibleAsync(parent, active.UserId)) eligible.Add(active.UserId);
                var before = SubTaskPlan.Capture(subTask);
                var noLongerEligible = subTask.Assignments.Where(x => x.RemovedAtUtc == null && !eligible.Contains(x.UserId))
                    .Select(x => x.UserId).ToArray();
                await SubTaskActivityWriter.SetParticipantsAsync(unitOfWork, subTask, userId, [],
                    "Subtask reopened for a new participation period.", capturePlanning: false, recordMembership: false);
                await unitOfWork.SaveChangesAsync();
                await SubTaskActivityWriter.SetParticipantsAsync(unitOfWork, subTask, userId, eligible, "",
                    capturePlanning: false, recordMembership: false);
                foreach (var removed in noLongerEligible)
                    await SubTaskActivityWriter.WriteAsync(unitOfWork, subTask, userId, TaskActivityType.UserUnassigned, removed);
                if (noLongerEligible.Length > 0)
                    await SubTaskPlanningHistoryWriter.WriteRevisionAsync(unitOfWork, subTask, userId, before);
            }
            else if (subTask.AssigneeUserId.HasValue && !await IsEligibleAsync(parent, subTask.AssigneeUserId.Value))
                await SubTaskActivityWriter.SetAssigneeAsync(unitOfWork, subTask, userId, null);
            return await TransitionAsync(subTask, userId, TaskStatus.Pending, TaskActivityType.TaskReopened);
        });

    public Task<IDataResult<SubTaskDto>> SubmitAsync(int taskId, int subTaskId, CreateSubTaskSubmissionDto dto, int userId)
    {
        var validation = SubTaskValidators.Submission.Validate(dto);
        if (!validation.IsValid) return Invalid<SubTaskDto>(validation);
        var ownerId = 0;
        return ChangeAsync(taskId, subTaskId, dto, userId, async (parent, subTask) =>
        {
            var assignment = subTask.ActiveAssignment(userId);
            if ((subTask.Assignments.Count > 0 ? assignment is null : subTask.AssigneeUserId != userId) ||
                parent.OwnerId == userId || !await IsEligibleAsync(parent, userId))
                return new ErrorResult(Messages.AuthorizationDenied);
            if (!subTask.CanSubmitWork(userId)) return new ConflictResult(InvalidState);
            ownerId = parent.OwnerId;

            var latest = await subTasks.GetLatestSubmissionAsync(taskId, subTaskId);
            var participantLatest = assignment is null ? null : await subTasks.GetAssignmentSubmissionAsync(assignment.Id);
            var submission = new SubTaskSubmission
            {
                SubTask = subTask, TaskRequestId = taskId, SubmittedByUserId = userId,
                Content = dto.Content.Trim(), RevisionNumber = checked((latest?.RevisionNumber ?? 0) + 1),
                Assignment = assignment, ParticipantRevision = assignment is null ? null : checked((participantLatest?.ParticipantRevision ?? 0) + 1)
            };
            await unitOfWork.GetRepository<SubTaskSubmission>().AddAsync(submission);
            return await TransitionParticipantAsync(subTask, assignment, userId, TaskStatus.InReview,
                TaskActivityType.SubmissionCreated, submission);
        }, ownerOnly: false, onCommitted: async item =>
        {
            await TryNotifyAsync(item, ownerId, NotificationType.TaskUpdated,
                "Subtask awaiting review", "A subtask submission is ready for your review.", "subtask_review_pending_v1");
            if (productAnalytics is not null)
            {
                await productAnalytics.EmitAuthoritativeAsync(
                    "subtask_submitted",
                    userId,
                    null,
                    new Dictionary<string, string?>
                    {
                        ["taskId"] = taskId.ToString(),
                        ["subTaskId"] = subTaskId.ToString()
                    });
            }
        });
    }

    public Task<IDataResult<SubTaskDto>> ReviewAsync(int taskId, int subTaskId, int submissionId,
        ReviewSubTaskSubmissionDto dto, int userId)
    {
        if (submissionId <= 0) return Invalid<SubTaskDto>(InvalidId);
        var validation = SubTaskValidators.Review.Validate(dto);
        if (!validation.IsValid) return Invalid<SubTaskDto>(validation);
        var recipient = 0;
        return ChangeAsync(taskId, subTaskId, dto, userId, async (parent, subTask) =>
        {
            if (subTask.Status != TaskStatus.InReview)
                return new ConflictResult(InvalidState);
            var selected = await unitOfWork.GetRepository<SubTaskSubmission>().GetAsync(x =>
                x.Id == submissionId && x.SubTaskId == subTaskId && x.TaskRequestId == taskId);
            var assignment = subTask.Assignments.SingleOrDefault(x => x.Id == selected?.AssignmentId &&
                x.RemovedAtUtc == null && x.Status == TaskStatus.InReview);
            var latest = subTask.Assignments.Count == 0
                ? await GetActionableSubmissionAsync(parent, subTaskId, subTask.AssigneeUserId, submissionId)
                : assignment is not null && await IsEligibleAsync(parent, assignment.UserId) &&
                  assignment.UserId != userId && !await unitOfWork.GetRepository<SubTaskSubmissionReview>()
                      .AnyAsync(x => x.SubTaskSubmissionId == submissionId)
                    ? await subTasks.GetAssignmentSubmissionAsync(assignment.Id) : null;
            if (latest?.Id != submissionId)
                return new ConflictResult("This submission is no longer actionable.");
            recipient = latest.SubmittedByUserId;

            var review = new SubTaskSubmissionReview
            {
                SubTaskSubmission = latest, ReviewerUserId = userId, Decision = dto.Decision,
                Feedback = string.IsNullOrWhiteSpace(dto.Feedback) ? null : dto.Feedback.Trim()
            };
            await unitOfWork.GetRepository<SubTaskSubmissionReview>().AddAsync(review);
            var approved = dto.Decision == TaskReviewDecision.Approved;
            return await TransitionParticipantAsync(subTask, assignment, userId, approved ? TaskStatus.Completed : TaskStatus.InProgress,
                approved ? TaskActivityType.SubmissionApproved : TaskActivityType.ChangesRequested, latest, review);
        }, onCommitted: async item =>
        {
            await TryNotifyAsync(item, recipient,
                NotificationType.TaskUpdated,
                dto.Decision == TaskReviewDecision.Approved ? "Subtask approved" : "Subtask changes requested",
                dto.Decision == TaskReviewDecision.Approved ? "Your subtask submission was approved." :
                    "The owner requested changes to your subtask submission.",
                dto.Decision == TaskReviewDecision.Approved ? "subtask_approved_v1" : "subtask_revision_requested_v1");
            if (productAnalytics is not null)
            {
                await productAnalytics.EmitAuthoritativeAsync(
                    dto.Decision == TaskReviewDecision.Approved ? "subtask_approved" : "subtask_revision_requested",
                    userId,
                    null,
                    new Dictionary<string, string?>
                    {
                        ["taskId"] = taskId.ToString(),
                        ["subTaskId"] = subTaskId.ToString()
                    });
            }
        });
    }

    private async Task<SubTaskSubmission?> GetActionableSubmissionAsync(TaskRequest parent, int subTaskId,
        int? assigneeId, int submissionId)
    {
        var latest = await subTasks.GetLatestSubmissionAsync(parent.Id, subTaskId);
        if (latest is null || latest.Id != submissionId || latest.SubmittedByUserId != assigneeId ||
            latest.SubmittedByUserId == parent.OwnerId || !await IsEligibleAsync(parent, latest.SubmittedByUserId) ||
            await unitOfWork.GetRepository<SubTaskSubmissionReview>().AnyAsync(x => x.SubTaskSubmissionId == submissionId))
            return null;
        return latest;
    }

    private async Task<IDataResult<T>> ReadAsync<T>(int taskId, int? subTaskId, int userId, Func<Task<T>> query)
    {
        if (taskId <= 0 || subTaskId is <= 0) return new ErrorDataResult<T>(InvalidId);
        await using var transaction = await unitOfWork.BeginTransactionAsync();
        await LockScopeAsync(taskId);
        if (!await collaboration.CanAccessAsync(taskId, userId))
            return new ErrorDataResult<T>(Messages.DataNotFound);
        if (subTaskId.HasValue)
        {
            await subTasks.LockSubTaskForReadAsync(taskId, subTaskId.Value);
            if (!await subTasks.HasActiveAsync(taskId, subTaskId.Value))
                return new ErrorDataResult<T>(Messages.DataNotFound);
        }
        var data = await query();
        await transaction.CommitAsync();
        return new SuccessDataResult<T>(data);
    }

    private async Task<IDataResult<SubTaskDto>> ChangeAsync(int taskId, int subTaskId, SubTaskCommandDto dto, int userId,
        Func<TaskRequest, SubTask, Task<IResult>> apply, bool ownerOnly = true, Func<SubTaskDto, Task>? onCommitted = null)
    {
        var result = await ChangeAsync(taskId, subTaskId, dto, userId, ownerOnly, apply,
            () => subTasks.GetDetailAsync(taskId, subTaskId, userId));
        if (result.Success && onCommitted is not null) await onCommitted(result.Data);
        return result;
    }

    private Task<IDataResult<T>> ChangeAsync<T>(int taskId, int subTaskId, SubTaskCommandDto dto, int userId,
        bool ownerOnly, Func<TaskRequest, SubTask, Task<IResult>> apply, Func<Task<T>> read)
    {
        if (subTaskId <= 0) return Invalid<T>(InvalidId);
        var validation = SubTaskValidators.Command.Validate(dto);
        if (!validation.IsValid) return Invalid<T>(validation);
        return WriteAsync<T>(taskId, userId, async parent =>
        {
            var subTask = await subTasks.GetActiveAsync(taskId, subTaskId);
            if (subTask is null) return (new ErrorDataResult<T>(Messages.DataNotFound), false);
            if (ownerOnly && parent.OwnerId != userId)
                return (new ErrorDataResult<T>(Messages.AuthorizationDenied), false);
            if (IsParentLocked(parent))
                return (new ConflictDataResult<T>(LockedParent), false);
            if (subTask.Version != dto.Version) return (new ConflictDataResult<T>(ConcurrentChange), false);
            var result = await apply(parent, subTask);
            if (!result.Success)
                return (result is IConflictResult ? new ConflictDataResult<T>(result.Message) :
                    new ErrorDataResult<T>(result.Message), false);
            var changed = await unitOfWork.SaveChangesAsync() > 0;
            return (new SuccessDataResult<T>(await read()), changed);
        });
    }

    private async Task<IDataResult<T>> WriteAsync<T>(int taskId, int userId,
        Func<TaskRequest, Task<(IDataResult<T> Result, bool Changed)>> apply)
    {
        if (taskId <= 0) return new ErrorDataResult<T>(InvalidId);
        IDataResult<T> result;
        bool changed;
        try
        {
            await using var transaction = await unitOfWork.BeginTransactionAsync();
            await LockScopeAsync(taskId);
            var parent = await subTasks.GetActiveParentAsync(taskId);
            if (parent is null || !await collaboration.CanAccessAsync(taskId, userId))
                return new ErrorDataResult<T>(Messages.DataNotFound);
            (result, changed) = await apply(parent);
            if (!result.Success) return result;
            await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            unitOfWork.DiscardTrackedChanges();
            return new ConflictDataResult<T>(ConcurrentChange);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                   { SqlState: PostgresErrorCodes.UniqueViolation,
                       TableName: "SubTaskSubmissions" or "SubTaskSubmissionReviews" or "SubTaskPlanningRevisions" or "SubTaskAssignments" })
        {
            unitOfWork.DiscardTrackedChanges();
            return new ConflictDataResult<T>(ConcurrentChange);
        }
        catch
        {
            unitOfWork.DiscardTrackedChanges();
            throw;
        }
        if (changed) await collaboration.PublishTaskChangedAsync(taskId);
        return result;
    }

    private async Task LockScopeAsync(int taskId)
    {
        // Take the workspace lock first. Parent writes and personal revocation conflict
        // with the shared parent lock, while sibling subtasks can still change in parallel.
        await subTasks.LockParentWorkspaceAsync(taskId);
        await subTasks.LockParentAsync(taskId, exclusive: false);
    }

    private async Task NotifyAssignmentAsync(SubTaskDto item, int actor, int? previous)
    {
        if (previous == item.AssigneeUserId) return;
        if (previous is int prior && prior != actor)
            await TryNotifyAsync(item, prior, NotificationType.TaskAssignment, "Subtask unassigned",
                "You are no longer assigned to a subtask.", "subtask_unassigned_v1");
        if (item.AssigneeUserId is int assignee && assignee != actor)
            await TryNotifyAsync(item, assignee, NotificationType.TaskAssignment, "Subtask assigned",
                "A subtask was assigned to you.", "subtask_assigned_v1");
    }

    private async Task TryNotifyAsync(SubTaskDto item, int recipient, NotificationType type, string title, string message, string templateKey)
    {
        try
        {
            await notifications.CreateTemplatedTaskNotificationAsync(recipient, type, title, message, item.TaskRequestId,
                templateKey, item.Title, redirectUrl: $"/tasks/task-detail/{item.TaskRequestId}?subtask={item.Id}");
        }
        catch (Exception)
        {
            unitOfWork.DiscardTrackedChanges();
            logger.LogWarning("Subtask notification delivery failed.");
        }
    }

    private Task<bool> IsEligibleAsync(TaskRequest parent, int userId) =>
        parent.WorkspaceId.HasValue ? IsActiveMemberAsync(parent.WorkspaceId.Value, userId)
        : parent.OwnerId == userId ? Task.FromResult(true) : shares.HasPermissionAsync(parent.Id, userId, TaskPermission.Edit);

    private async Task<bool> IsActiveMemberAsync(int workspaceId, int userId) =>
        await workspaces.GetActiveMembershipAsync(workspaceId, userId) is not null;

    private async Task<IResult> TransitionAsync(SubTask subTask, int actorId, TaskStatus status, TaskActivityType type,
        SubTaskSubmission? submission = null, SubTaskSubmissionReview? review = null)
    {
        var previous = subTask.Status;
        subTask.Status = status;
        await SubTaskActivityWriter.WriteAsync(unitOfWork, subTask, actorId, type, from: previous, to: status,
            submission: submission, review: review);
        return new SuccessResult();
    }

    private async Task<bool> EligibleParticipantsAsync(TaskRequest parent, IReadOnlyList<int> users)
    {
        if (users.Count > 1 && users.Contains(parent.OwnerId)) return false;
        foreach (var user in users)
            if (!await IsEligibleAsync(parent, user)) return false;
        return true;
    }

    private async Task NotifyMembershipAsync(SubTaskDto item, int actor, IReadOnlyList<int> before, IReadOnlyList<int> after)
    {
        foreach (var removed in before.Except(after).Where(x => x != actor))
            await TryNotifyAsync(item, removed, NotificationType.TaskAssignment, "Subtask unassigned", "You are no longer assigned to a subtask.", "subtask_unassigned_v1");
        foreach (var added in after.Except(before).Where(x => x != actor))
            await TryNotifyAsync(item, added, NotificationType.TaskAssignment, "Subtask assigned", "A subtask was assigned to you.", "subtask_assigned_v1");
    }

    private async Task<IResult> TransitionParticipantAsync(SubTask child, SubTaskAssignment? assignment, int actor,
        TaskStatus state, TaskActivityType type, SubTaskSubmission submission, SubTaskSubmissionReview? review = null)
    {
        if (assignment is null) return await TransitionAsync(child, actor, state, type, submission, review);
        var previous = child.Status;
        child.ChangeParticipantStatus(assignment, state);
        await SubTaskActivityWriter.WriteAsync(unitOfWork, child, actor, type, from: previous, to: child.Status,
            submission: submission, review: review);
        return new SuccessResult();
    }

    private Task RecordAsync(SubTask subTask, int actorId, TaskActivityType type) =>
        SubTaskActivityWriter.WriteAsync(unitOfWork, subTask, actorId, type);

    private static bool IsEditable(SubTask subTask) => subTask.Status is TaskStatus.Pending or TaskStatus.InProgress;

    private static bool IsParentLocked(TaskRequest parent) =>
        parent.Status is TaskStatus.Completed or TaskStatus.Cancelled or TaskStatus.InReview;

    private static bool DueDateIsPast(CreateSubTaskDto dto) =>
        dto.DueDate.HasValue && dto.DueDate.Value < TaskCalendar.LocalDay(DateTime.UtcNow, dto.UtcOffsetMinutes);

    private static Task<IDataResult<T>> Invalid<T>(string message) =>
        Task.FromResult<IDataResult<T>>(new ErrorDataResult<T>(message));

    private static Task<IDataResult<T>> Invalid<T>(FluentValidation.Results.ValidationResult validation, string? legacyMessage = null) =>
        Task.FromResult<IDataResult<T>>(new InputValidationResult<T>(validation, legacyMessage));
}
