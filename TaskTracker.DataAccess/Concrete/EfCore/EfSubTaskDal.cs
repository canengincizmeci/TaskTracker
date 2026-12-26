using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.DataAccess.Abstract;
using TaskTracker.Entities.DTOs;
using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.DataAccess.Concrete.EfCore;

public class EfSubTaskDal(TaskTrackerDbContext context) : ISubTaskDal
{
    public Task LockParentAsync(int taskId, bool exclusive, CancellationToken ct = default) => exclusive
        ? LockAsync($"""SELECT "Id" FROM "TaskRequests" WHERE "Id" = {taskId} FOR NO KEY UPDATE""", ct)
        : LockAsync($"""SELECT "Id" FROM "TaskRequests" WHERE "Id" = {taskId} FOR SHARE""", ct);

    public Task LockParentWorkspaceAsync(int taskId, CancellationToken ct = default) => LockAsync($"""
        SELECT w."Id" FROM "Workspaces" w
        JOIN "TaskRequests" t ON t."WorkspaceId" = w."Id"
        WHERE t."Id" = {taskId} FOR SHARE OF w
        """, ct);

    public Task LockWorkspaceForMemberRemovalAsync(int workspaceId, CancellationToken ct = default) =>
        LockAsync($"""SELECT "Id" FROM "Workspaces" WHERE "Id" = {workspaceId} FOR NO KEY UPDATE""", ct);

    public Task LockSubTaskForReadAsync(int taskId, int subTaskId, CancellationToken ct = default) => LockAsync($"""
        SELECT "Id" FROM "SubTasks" WHERE "TaskRequestId" = {taskId} AND "Id" = {subTaskId} FOR SHARE
        """, ct);

    public Task LockSubTaskForWriteAsync(int taskId, int subTaskId, CancellationToken ct = default) => LockAsync($"""
        SELECT "Id" FROM "SubTasks" WHERE "TaskRequestId" = {taskId} AND "Id" = {subTaskId} FOR NO KEY UPDATE
        """, ct);

    public Task<bool> HasWorkingAccessEpochSchemaAsync(CancellationToken ct = default) =>
        context.Database.IsNpgsql()
            ? context.Database.SqlQueryRaw<bool>(
                "SELECT to_regclass('public.\"TaskWorkingAccessEpochs\"') IS NOT NULL AS \"Value\"").SingleAsync(ct)
            : Task.FromResult(true);

    public void TouchSubTask(SubTask subTask) =>
        context.Entry(subTask).Property(x => x.Version).IsModified = true;

    private Task LockAsync(FormattableString sql, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Subtask workflow locks require a transaction.");

        // SQLite's default write transaction already serializes writers for the database.
        return context.Database.IsNpgsql() ? context.Database.ExecuteSqlInterpolatedAsync(sql, ct) : Task.CompletedTask;
    }

    private IQueryable<SubTask> Active(int taskId) =>
        context.SubTasks.Where(x => x.TaskRequestId == taskId && x.Activity);

    public Task<TaskRequest?> GetActiveParentAsync(int taskId, CancellationToken ct = default) =>
        context.TaskRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == taskId && x.Activity, ct);

    private IQueryable<SubTask> Open() => context.SubTasks.Where(x => x.Activity &&
        (x.Status == TaskStatus.Pending || x.Status == TaskStatus.InProgress || x.Status == TaskStatus.InReview));

    public Task<SubTask?> GetActiveAsync(int taskId, int subTaskId, CancellationToken ct = default) =>
        Active(taskId).Include(x => x.Assignments).SingleOrDefaultAsync(x => x.Id == subTaskId, ct);

    public Task<bool> HasActiveAsync(int taskId, int subTaskId, CancellationToken ct = default) =>
        Active(taskId).AnyAsync(x => x.Id == subTaskId, ct);

    private IQueryable<SubTaskDto> Details(IQueryable<SubTask> query, int userId) =>
        from x in query
        let parent = x.TaskRequest
        let unlocked = parent.Status == TaskStatus.Pending || parent.Status == TaskStatus.InProgress
        let owner = unlocked && parent.OwnerId == userId
        let editable = x.Status == TaskStatus.Pending || x.Status == TaskStatus.InProgress
        let tracked = x.Assignments.Any()
        let active = x.Assignments.Where(a => a.RemovedAtUtc == null)
        let assigned = active.Any(a => a.UserId == userId)
        let pending = active.Where(a => x.Status == TaskStatus.InReview && a.Status == TaskStatus.InReview &&
            (parent.WorkspaceId == null
                ? a.UserId == parent.OwnerId || parent.TaskShares.Any(s => s.SharedWithUserId == a.UserId &&
                    s.Permission >= TaskPermission.Edit && s.Permission <= TaskPermission.Manage)
                : parent.Workspace!.Members.Any(m => m.UserId == a.UserId && m.IsActive)))
        let delegated = x.AssigneeUserId != null && x.AssigneeUserId != parent.OwnerId
        let latestId = context.SubTaskSubmissions.Where(s => s.SubTaskId == x.Id && s.TaskRequestId == x.TaskRequestId)
            .OrderByDescending(s => s.RevisionNumber).Select(s => (int?)s.Id).FirstOrDefault()
        let eligible = unlocked && (editable || x.Status == TaskStatus.InReview) &&
            (tracked ? assigned || !active.Any() && parent.OwnerId == userId : (x.AssigneeUserId ?? parent.OwnerId) == userId) &&
            (parent.WorkspaceId == null ? parent.OwnerId == userId || parent.TaskShares.Any(s =>
                s.SharedWithUserId == userId && s.Permission >= TaskPermission.Edit && s.Permission <= TaskPermission.Manage)
                : parent.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive))
        let reviewable = owner && x.Status == TaskStatus.InReview && x.AssigneeUserId != null &&
            (parent.WorkspaceId == null ? x.AssigneeUserId == parent.OwnerId || parent.TaskShares.Any(s => s.SharedWithUserId == x.AssigneeUserId &&
                s.Permission >= TaskPermission.Edit && s.Permission <= TaskPermission.Manage)
                : parent.Workspace!.Members.Any(m => m.UserId == x.AssigneeUserId && m.IsActive)) &&
            latestId != null && context.SubTaskSubmissions.Any(s => s.Id == latestId && s.SubmittedByUserId == x.AssigneeUserId &&
                !context.SubTaskSubmissionReviews.Any(r => r.SubTaskSubmissionId == s.Id))
        let solePending = pending.Count() == 1 ? pending.Select(a => (int?)a.Id).FirstOrDefault() : null
        select new SubTaskDto(x.Id, x.TaskRequestId, x.CreatedByUserId, x.AssigneeUserId,
            x.Version, x.Title, x.Description, x.Priority, x.Status, x.DueDate, x.CreatedAt,
            tracked ? context.SubTaskSubmissions.Where(s => solePending != null && s.AssignmentId == solePending)
                .OrderByDescending(s => s.ParticipantRevision).Select(s => (int?)s.Id).FirstOrDefault()
                : x.Status == TaskStatus.InReview ? latestId : null)
        {
            AssigneeUserName = x.Assignee == null ? null : x.Assignee.UserName,
            Participants = active.OrderBy(a => a.UserId).Select(a => new SubTaskParticipantDto(
                a.Id, a.UserId, a.User.UserName, a.Status,
                context.SubTaskSubmissions.Where(s => s.AssignmentId == a.Id).OrderByDescending(s => s.ParticipantRevision)
                    .Select(s => (int?)s.Id).FirstOrDefault(),
                context.SubTaskSubmissions.Where(s => s.AssignmentId == a.Id).OrderByDescending(s => s.ParticipantRevision)
                    .Select(s => context.SubTaskSubmissionReviews.Any(r => r.SubTaskSubmissionId == s.Id &&
                        r.Decision == TaskReviewDecision.ChangesRequested)).FirstOrDefault())).ToList(),
            Capabilities = new SubTaskCapabilitiesDto(owner && editable, owner,
                owner && (editable || tracked && x.Status == TaskStatus.InReview),
                eligible && (tracked && assigned
                    ? active.Any(a => a.UserId == userId && a.Status == TaskStatus.Pending)
                    : x.Status == TaskStatus.Pending),
                owner && editable && (tracked ? !active.Any(a => a.UserId != parent.OwnerId && a.Status != TaskStatus.Completed) : !delegated),
                eligible && (tracked ? active.Any(a => a.UserId == userId && a.Status == TaskStatus.InProgress)
                    : x.AssigneeUserId == userId && x.Status == TaskStatus.InProgress), tracked ? owner && pending.Any() : reviewable,
                owner && (editable || x.Status == TaskStatus.InReview),
                owner && (x.Status == TaskStatus.Completed || x.Status == TaskStatus.Cancelled))
        };

    public Task<SubTaskDto> GetDetailAsync(int taskId, int subTaskId, int userId, CancellationToken ct = default) =>
        Details(Active(taskId).Where(x => x.Id == subTaskId), userId).SingleAsync(ct);

    public Task<List<SubTaskDto>> ListAsync(int taskId, int userId, CancellationToken ct = default) =>
        Details(Active(taskId).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id), userId).ToListAsync(ct);

    public Task<List<AssignedSubTaskDto>> ListAssignedAsync(int userId) => OpenAssignments(userId)
        .Where(x => x.TaskRequest.Status != TaskStatus.Completed && x.TaskRequest.Status != TaskStatus.Cancelled &&
            (x.TaskRequest.WorkspaceId != null
                ? x.TaskRequest.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive)
                : x.TaskRequest.OwnerId == userId || x.TaskRequest.TaskShares.Any(s =>
                    s.SharedWithUserId == userId && s.Permission >= TaskPermission.Edit &&
                    s.Permission <= TaskPermission.Manage)))
        .OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id)
        .Select(x => new AssignedSubTaskDto(x.Id, x.TaskRequestId, x.TaskRequest.Title, x.TaskRequest.Status,
            x.Title, x.Priority, x.Status, x.DueDate)).ToListAsync();

    public Task<bool> HasOpenAsync(int taskId) => Open().AnyAsync(x => x.TaskRequestId == taskId);

    private IQueryable<SubTask> OpenAssignments(int userId) => Open()
        .Where(x => (x.Assignments.Any(a => a.UserId == userId && a.RemovedAtUtc == null) ||
            !x.Assignments.Any() && x.AssigneeUserId == userId) && x.TaskRequest.Activity).OrderBy(x => x.Id);

    public Task<List<SubTask>> GetOpenTaskAssignmentsAsync(int taskId, int userId) =>
        OpenAssignments(userId).Where(x => x.TaskRequestId == taskId).Include(x => x.Assignments).ToListAsync();

    public Task<List<SubTask>> GetOpenWorkspaceAssignmentsAsync(int workspaceId, int userId) =>
        OpenAssignments(userId).Where(x => x.TaskRequest.WorkspaceId == workspaceId).Include(x => x.Assignments).ToListAsync();

    private IQueryable<SubTaskSubmission> Submissions(int taskId, int subTaskId) =>
        context.SubTaskSubmissions.Where(x => x.TaskRequestId == taskId && x.SubTaskId == subTaskId)
            .OrderByDescending(x => x.RevisionNumber);

    public Task<SubTaskSubmission?> GetLatestSubmissionAsync(int taskId, int subTaskId) =>
        Submissions(taskId, subTaskId).FirstOrDefaultAsync();

    public Task<SubTaskSubmission?> GetAssignmentSubmissionAsync(int assignmentId) =>
        context.SubTaskSubmissions.Where(x => x.AssignmentId == assignmentId)
            .OrderByDescending(x => x.ParticipantRevision).FirstOrDefaultAsync();

    public Task<List<SubTaskSubmissionDto>> GetSubmissionsAsync(int taskId, int subTaskId, CancellationToken ct = default) =>
        (from submission in Submissions(taskId, subTaskId)
         join review in context.SubTaskSubmissionReviews on submission.Id equals review.SubTaskSubmissionId into reviews
         from review in reviews.DefaultIfEmpty()
         orderby submission.RevisionNumber descending
         select new SubTaskSubmissionDto(submission.Id, submission.RevisionNumber, submission.SubmittedByUserId,
             submission.Content, submission.CreatedAt, review == null ? null :
                 new SubTaskReviewDto(review.Id, review.ReviewerUserId, review.Decision, review.Feedback, review.CreatedAt)
                 { ReviewerUserName = review.ReviewerUser.UserName, IsSelfReview = review.ReviewerUserId == submission.SubmittedByUserId })
         {
             SubmittedByUserName = submission.SubmittedByUser.UserName,
             DeliveryFileCount = submission.DeliveryFileCount, AssignmentId = submission.AssignmentId,
             ParticipantRevision = submission.ParticipantRevision
         })
        .ToListAsync(ct);

    public Task<List<SubTaskActivityDto>> GetActivitiesAsync(int taskId, int subTaskId, CancellationToken ct = default) => context.SubTaskActivities
        .Where(x => x.TaskRequestId == taskId && x.SubTaskId == subTaskId)
        .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
        .Select(x => new SubTaskActivityDto(x.Id, x.ActorUserId, x.ActivityType, x.CreatedAt,
            x.TargetUserId, x.SubmissionId, x.ReviewId, x.FromStatus, x.ToStatus)
        { ActorUserName = x.ActorUser.UserName, TargetUserName = x.TargetUser == null ? null : x.TargetUser.UserName })
        .ToListAsync(ct);
}
