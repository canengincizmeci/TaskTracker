using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.Abstract;

public interface ITaskInvitationOutbox
{
    Task<Guid> EnqueueAsync(TaskShareInvitation invitation);
}
