using TaskTracker.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Entities.DTOs;
using TaskTracker.Core.Utilities.Results;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace TaskTracker.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class TaskShareController : ControllerBase
    {
        private static readonly Meter InvitationMeter = new("TaskTracker.Invitations");
        private static readonly Histogram<double> InvitationDuration =
            InvitationMeter.CreateHistogram<double>("invitation.api.duration", "ms");
        private readonly ITaskShareService _taskShareService;
        private readonly ICurrentUserService _currentUserService;

        public TaskShareController(ITaskShareService taskShareService, ICurrentUserService currentUserService)
        {
            _taskShareService = taskShareService;
            _currentUserService = currentUserService;
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPost("invite-user")]
        public async Task<IActionResult> InviteUserToTask(InviteUserToTaskDto dto)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = await _taskShareService.InviteUserToTask(dto);
                if (result is IInputValidationResult validation) return ValidationResponse.BadRequest(HttpContext, validation.Failures);
                return result.Success ? Ok(result.Message) : BadRequest(result.Message);
            }
            finally { InvitationDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPost("accept-invitation/{invitationId}")]
        public async Task<IActionResult> AcceptTaskInvitation(int invitationId)
        {
            var result = await _taskShareService.AcceptTaskInvitationAsync(invitationId);

            if (!result.Success)
                return BadRequest(result.Message);

            return Ok(result.Message);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPost("reject-invitation/{invitationId}")]
        public async Task<IActionResult> RejectTaskInvitation(int invitationId)
        {
            var result = await _taskShareService.RejectTaskInvitationAsync(invitationId);

            if (!result.Success)
                return BadRequest(result.Message);

            return Ok(result.Message);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPost("invitations/{invitationId:int}/respond")]
        public async Task<IActionResult> RespondToInvitation(int invitationId, RespondToTaskInvitationDto dto)
        {
            if (dto.Accept is not bool accept)
                return ValidationResponse.BadRequest(HttpContext, nameof(dto.Accept), "required");
            var result = await _taskShareService.RespondToInvitationAsync(invitationId, accept, dto.ResponseMessage,
                dto.CollaborativeMlConsentPolicyVersion);
            return ToActionResult(result);
        }
        [Authorize(Roles = "User,Admin")]
        [HttpGet("get-user-invitations")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> GetMyPendingInvitationsAsync()
        {
            var result = await _taskShareService.GetMyPendingInvitationsAsync();

            if (!result.Success)
                return BadRequest(result.Message);

            return Ok(result.Data);

        }  

        [Authorize(Roles = "User,Admin")]
        [HttpGet("invitation-details/{invitationId}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> GetInvitation(int invitationId)
        {
            var result = await _taskShareService.GetInvitationAsync(invitationId);
            return result.Success ? Ok(result.Data) : BadRequest(result.Message);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpGet("task-participants/{taskId}")]
        public async Task<IActionResult> GetParticipants(int taskId)
        {
            var result = await _taskShareService.GetParticipantsAsync(taskId);
            return result.Success ? Ok(result.Data) : BadRequest(result.Message);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpGet("user-shared-tasks")]
        public async Task<IActionResult> GetMySharedTasksAsync()
        {
            var result = await _taskShareService.GetMySharedTasksAsync();

            if (!result.Success)
                return BadRequest(result.Message);

            return Ok(result.Data);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpGet("shared-task-details/{taskShareId}")]
        public async Task<IActionResult> GetSharedTaskDetailsAsync(int taskShareId)
        {
            int? currentUserId = _currentUserService.UserId;
            if (!currentUserId.HasValue)
                return Unauthorized(Messages.AuthorizationDenied);

            var result = await _taskShareService.GetSharedTaskDetailsAsync(taskShareId, currentUserId.Value);

            if (!result.Success)
                return BadRequest(result.Message);

            return Ok(result.Data);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpGet("task/{taskId:int}/outgoing-invitations")]
        public async Task<IActionResult> GetOutgoingInvitations(int taskId)
        {
            var result = await _taskShareService.GetOutgoingInvitationsAsync(taskId);
            return result.Success ? Ok(result.Data) : BadRequest(result.Message);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPost("invitations/{invitationId:int}/cancel")]
        public async Task<IActionResult> CancelInvitation(int invitationId, TaskWorkflowCommandDto dto)
        {
            var result = await _taskShareService.CancelInvitationAsync(invitationId, dto.Version);
            return ToActionResult(result);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPut("task/{taskId:int}/participants/{userId:int}/permission")]
        public async Task<IActionResult> UpdatePermission(int taskId, int userId, UpdateParticipantPermissionDto dto)
        {
            var result = await _taskShareService.UpdateParticipantPermissionAsync(taskId, userId, dto);
            return ToActionResult(result);
        }

        [Authorize(Roles = "User,Admin")]
        [HttpPost("task/{taskId:int}/participants/{userId:int}/remove")]
        public async Task<IActionResult> RemoveParticipant(int taskId, int userId, TaskWorkflowCommandDto dto)
        {
            var result = await _taskShareService.RemoveParticipantAsync(taskId, userId, dto.Version);
            return ToActionResult(result);
        }

        private IActionResult ToActionResult(TaskTracker.Core.Utilities.Results.IResult result) =>
            result.Success ? Ok(result.Message) : result switch
        {
            IInputValidationResult validation => ValidationResponse.BadRequest(HttpContext, validation.Failures),
            IConflictResult => Conflict(new { code = "conflict", message = ApiMessageLocalization.Text(result.Message) }),
            _ when result.Message == Messages.AuthorizationDenied => StatusCode(403, result.Message),
            _ => BadRequest(result.Message)
        };

    }
}
