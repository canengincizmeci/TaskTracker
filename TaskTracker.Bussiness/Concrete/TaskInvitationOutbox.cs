using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.Concrete;

public sealed class TaskInvitationOutbox(IUnitOfWork unitOfWork) : ITaskInvitationOutbox
{
    public async Task<Guid> EnqueueAsync(TaskShareInvitation invitation)
    {
        var item = new BusinessOutboxMessage
        {
            EventId = Guid.NewGuid(), Invitation = invitation, TaskId = invitation.TaskRequestId,
            InvitedUserId = invitation.InvitedUserId, CreatedAtUtc = invitation.CreatedAt,
            NextAttemptAtUtc = invitation.CreatedAt
        };
        await unitOfWork.GetRepository<BusinessOutboxMessage>().AddAsync(item);
        return item.EventId;
    }
}
