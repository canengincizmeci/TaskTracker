using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.Concrete;

internal static class TaskCollaborativeMlConsentHistory
{
    internal static Task<TaskCollaborativeMlConsentEvent?> LatestAsync(IUnitOfWork unitOfWork, int taskId, int userId) =>
        unitOfWork.GetRepository<TaskCollaborativeMlConsentEvent>().GetAsync(
            x => x.TaskRequestId == taskId && x.ActorUserId == userId,
            q => q.AsNoTracking().OrderByDescending(x => x.Id));

    internal static bool IsGranted(TaskCollaborativeMlConsentEvent? decision, DateTime accessSince) =>
        decision is { Granted: true, PolicyVersion: TaskCollaborativeMlConsentEvent.CurrentPolicyVersion } &&
        // PostgreSQL persists at microsecond precision even if the current context still tracks the original ticks.
        decision.AccessStartedAtUtc.Ticks / TimeSpan.TicksPerMicrosecond == accessSince.Ticks / TimeSpan.TicksPerMicrosecond;

    internal static Task AddAsync(IUnitOfWork unitOfWork, TaskRequest task, int actorId, bool granted,
        DateTime now, DateTime accessSince) =>
        unitOfWork.GetRepository<TaskCollaborativeMlConsentEvent>().AddAsync(new TaskCollaborativeMlConsentEvent
        {
            TaskRequest = task, ActorUserId = actorId, Granted = granted, OccurredAtUtc = now, AccessStartedAtUtc = accessSince,
            PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
        });
}
