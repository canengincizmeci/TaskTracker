using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.Concrete;

internal static class SubTaskPlanningHistoryWriter
{
    internal static Task WriteRevisionAsync(IUnitOfWork unitOfWork, SubTask subTask, int actorId, SubTaskPlan before) =>
        unitOfWork.GetRepository<SubTaskPlanningRevision>().AddAsync(new SubTaskPlanningRevision
        {
            SubTask = subTask, TaskRequestId = subTask.TaskRequestId,
            SubTaskVersion = checked(subTask.Version + 1), ChangedByUserId = actorId,
            Before = before, After = SubTaskPlan.Capture(subTask)
        });
}
