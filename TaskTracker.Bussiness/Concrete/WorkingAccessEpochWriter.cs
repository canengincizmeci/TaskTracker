using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.DataAccess.Abstract;

namespace TaskTracker.Bussiness.Concrete;

internal static class WorkingAccessEpochWriter
{
    internal static Task<TaskWorkingAccessEpoch?> LatestAsync(IUnitOfWork unitOfWork, int taskId, int userId) =>
        unitOfWork.GetRepository<TaskWorkingAccessEpoch>().GetAsync(
            x => x.TaskRequestId == taskId && x.UserId == userId,
            q => q.AsNoTracking().OrderByDescending(x => x.EpochSequence).ThenByDescending(x => x.Id));

    internal static async Task<TaskWorkingAccessEpoch?> LatestOpenAsync(IUnitOfWork unitOfWork, int taskId, int userId)
    {
        var latest = await LatestAsync(unitOfWork, taskId, userId);
        return latest is { AccessEndedAtUtc: null } ? latest : null;
    }

    internal static async Task<TaskWorkingAccessEpoch?> RecordTransitionAsync(
        IUnitOfWork unitOfWork,
        ISubTaskDal subTaskDal,
        TaskRequest task,
        int userId,
        string transitionType,
        DateTime occurredAtUtc,
        bool closesEpoch,
        string? sourceTransitionType = null,
        int? sourceTransitionId = null,
        CancellationToken ct = default)
    {
        if (!await subTaskDal.HasWorkingAccessEpochSchemaAsync(ct))
            return null;

        var latest = await LatestAsync(unitOfWork, task.Id, userId);

        // Idempotent replay / duplicate transition protection.
        if (latest is not null &&
            latest.TransitionType == transitionType &&
            latest.SourceTransitionType == sourceTransitionType &&
            latest.SourceTransitionId == sourceTransitionId)
        {
            return latest;
        }

        if (closesEpoch && latest is { AccessEndedAtUtc: not null } && latest.TransitionType == transitionType)
            return latest;

        if (!closesEpoch && latest is { AccessEndedAtUtc: null } && latest.TransitionType == transitionType)
            return latest;

        var nextSequence = (latest?.EpochSequence ?? 0) + 1;
        var startedAt = closesEpoch && latest is not null && latest.AccessStartedAtUtc <= occurredAtUtc
            ? latest.AccessStartedAtUtc
            : occurredAtUtc;

        var epoch = new TaskWorkingAccessEpoch
        {
            TaskRequestId = task.Id,
            TaskRequest = task.Id == 0 ? task : null!,
            WorkspaceId = task.WorkspaceId,
            UserId = userId,
            EpochSequence = nextSequence,
            AccessStartedAtUtc = startedAt,
            AccessEndedAtUtc = closesEpoch ? occurredAtUtc : null,
            TransitionType = transitionType,
            SourceTransitionType = sourceTransitionType,
            SourceTransitionId = sourceTransitionId is > 0 ? sourceTransitionId : null
        };

        await unitOfWork.GetRepository<TaskWorkingAccessEpoch>().AddAsync(epoch);
        return epoch;
    }
}
