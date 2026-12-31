using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Abstract;

namespace TaskTracker.DataAccess.Concrete.EfCore;

public sealed class EfTaskMlPredictionDal(TaskTrackerDbContext context) : ITaskMlPredictionDal
{
    public async Task<TaskMlPredictionSourceRecord?> GetTaskForPredictionAsync(
        int taskId,
        int userId,
        CancellationToken ct = default)
    {
        var task = await context.TaskRequests
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == taskId, ct);

        if (task is null || !task.Activity || task.DeletedAt.HasValue)
            return null;

        bool canReadWorkflow;
        if (task.WorkspaceId.HasValue)
        {
            canReadWorkflow = await context.WorkspaceMembers
                .AsNoTracking()
                .AnyAsync(m =>
                    m.WorkspaceId == task.WorkspaceId.Value &&
                    m.UserId == userId &&
                    m.IsActive &&
                    m.RemovedAt == null, ct);
        }
        else
        {
            canReadWorkflow = task.OwnerId == userId ||
                await context.TaskShares
                    .AsNoTracking()
                    .AnyAsync(s =>
                        s.TaskRequestId == taskId &&
                        s.SharedWithUserId == userId &&
                        s.Permission >= TaskPermission.View &&
                        s.Permission <= TaskPermission.Manage, ct);
        }

        if (!canReadWorkflow)
        {
            return new TaskMlPredictionSourceRecord
            {
                Task = task,
                Snapshot = null,
                Activities = [],
                CanReadWorkflow = false
            };
        }

        var snapshot = await context.TaskPlanningSnapshots
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TaskRequestId == taskId, ct);

        var activities = await context.TaskActivities
            .AsNoTracking()
            .Where(x => x.TaskRequestId == taskId)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Select(x => new TaskActivity
            {
                Id = x.Id,
                TaskRequestId = x.TaskRequestId,
                ActorUserId = x.ActorUserId,
                ActivityType = x.ActivityType,
                CreatedAt = x.CreatedAt,
                FromStatus = x.FromStatus,
                ToStatus = x.ToStatus
            })
            .ToListAsync(ct);

        return new TaskMlPredictionSourceRecord
        {
            Task = task,
            Snapshot = snapshot,
            Activities = activities,
            CanReadWorkflow = true
        };
    }

    public Task<UserMlInferenceConsentEvent?> GetLatestInferenceConsentAsync(
        int userId,
        CancellationToken ct = default) =>
        context.UserMlInferenceConsentEvents
            .AsNoTracking()
            .Where(x =>
                x.UserId == userId &&
                x.Scope == UserMlInferenceConsentEvent.ScopeExperimentalPrediction)
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);

    public async Task AddInferenceConsentEventAsync(
        UserMlInferenceConsentEvent consentEvent,
        CancellationToken ct = default)
    {
        context.UserMlInferenceConsentEvents.Add(consentEvent);
        await context.SaveChangesAsync(ct);
    }
}
