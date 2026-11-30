using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract
{
    public interface ITaskShareService
    {
        Task<IResult> InviteUserToTask(InviteUserToTaskDto dto);
        Task<IResult> AcceptTaskInvitationAsync(int invitationId);
        Task<IResult> RejectTaskInvitationAsync(int invitationId);
        Task<IResult> RespondToInvitationAsync(int invitationId, bool accept, string? responseMessage,
            string? collaborativeMlConsentPolicyVersion = null);
        Task<IDataResult<List<TaskInvitationDto>>> GetMyPendingInvitationsAsync();
        Task<IDataResult<TaskInvitationDto>> GetInvitationAsync(int invitationId);
        Task<IDataResult<List<TaskParticipantDto>>> GetParticipantsAsync(int taskId);
        Task<IDataResult<List<SharedTaskDto>>> GetMySharedTasksAsync();
        Task<IDataResult<SharedTaskDto>> GetSharedTaskDetailsAsync(int taskShareId,int currentUserId);
        Task<IDataResult<List<OutgoingTaskInvitationDto>>> GetOutgoingInvitationsAsync(int taskId);
        Task<IResult> CancelInvitationAsync(int invitationId, long version);
        Task<IResult> UpdateParticipantPermissionAsync(int taskId, int userId, UpdateParticipantPermissionDto dto);
        Task<IResult> RemoveParticipantAsync(int taskId, int userId, long version);


    }
}
