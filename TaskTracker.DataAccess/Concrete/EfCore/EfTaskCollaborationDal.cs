using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Abstract;

namespace TaskTracker.DataAccess.Concrete.EfCore;

public class EfTaskCollaborationDal : ITaskCollaborationDal
{
    private readonly TaskTrackerDbContext _context;

    public EfTaskCollaborationDal(TaskTrackerDbContext context)
    {
        _context = context;
    }

    public Task<bool> CanAccessAsync(int taskId, int userId, CancellationToken ct = default) => _context.TaskRequests.AnyAsync(x =>
        x.Id == taskId && x.Activity &&
        (x.WorkspaceId == null && (x.OwnerId == userId || x.TaskShares.Any(s =>
             s.SharedWithUserId == userId && s.Permission >= TaskPermission.View &&
             s.Permission <= TaskPermission.Manage)) ||
         x.WorkspaceId != null && x.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive)), ct);

    public async Task<List<TaskActivity>> GetActivitiesAsync(int taskId)
    {
        var items = await _context.TaskActivities.AsNoTracking().Where(x => x.TaskRequestId == taskId)
            .Include(x => x.ActorUser).Include(x => x.TargetUser).Include(x => x.Submission).Include(x => x.ReopeningDetail)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(100).ToListAsync();
        items.Reverse();
        return items;
    }

    public Task<TaskActivity?> GetActivityAsync(int activityId) => _context.TaskActivities.AsNoTracking()
        .Include(x => x.ActorUser).Include(x => x.TargetUser).Include(x => x.Submission).Include(x => x.ReopeningDetail)
        .SingleOrDefaultAsync(x => x.Id == activityId);

    public async Task<List<TaskMessage>> GetMessagesAsync(int taskId)
    {
        var items = await _context.TaskMessages.AsNoTracking().Where(x => x.TaskRequestId == taskId)
            .Include(x => x.SenderUser).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Take(100).ToListAsync();
        items.Reverse();
        return items;
    }
}
