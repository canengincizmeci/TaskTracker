using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.API.Services;

namespace TaskTracker.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class NotificationController : ControllerBase
    {
        private readonly INotificationService _notificationService;
        private readonly ICurrentUserService _currentUserService;

        public NotificationController(INotificationService notificationService, ICurrentUserService currentUserService)
        {
            _notificationService = notificationService;
            _currentUserService = currentUserService;
        }

        [HttpGet("user-notifications")]
        [Authorize(Roles = "Admin,User")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> UserNotifications([FromServices] NotificationInbox inbox,
            [FromQuery] int pageSize = NotificationInbox.DefaultPageSize, [FromQuery] int? beforeId = null,
            CancellationToken ct = default)
        {
            if (pageSize is < 1 or > NotificationInbox.MaxPageSize)
                return ValidationResponse.BadRequest(HttpContext, "PageSize", "invalid_value");
            var result = await inbox.ReadPageAsync(_currentUserService.UserId, pageSize, beforeId, ct);
            if (result is null) return ValidationResponse.BadRequest(HttpContext, "BeforeId", "invalid_value");
            if (result.NextBeforeId is int next) Response.Headers["X-Next-Before-Id"] = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Ok(result.Items);
        }

        [HttpGet("user-notifications/page")]
        [Authorize(Roles = "Admin,User")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> NotificationPage([FromServices] NotificationInbox inbox,
            [FromQuery] int pageSize = NotificationInbox.DefaultPageSize, [FromQuery] int? beforeId = null,
            CancellationToken ct = default)
        {
            if (pageSize is < 1 or > NotificationInbox.MaxPageSize)
                return ValidationResponse.BadRequest(HttpContext, "PageSize", "invalid_value");
            var result = await inbox.ReadPageAsync(_currentUserService.UserId, pageSize, beforeId, ct);
            return result is null ? ValidationResponse.BadRequest(HttpContext, "BeforeId", "invalid_value") : Ok(result);
        }

        [HttpGet("unread-count")]
        [Authorize(Roles = "Admin,User")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> UnreadCount([FromServices] NotificationInbox inbox, CancellationToken ct) =>
            Ok(new { count = await inbox.UnreadCountAsync(_currentUserService.UserId, ct) });
        [HttpPost("mark-as-read/{notificationId}")]
        [Authorize(Roles = "Admin,User")]
        public async Task<IActionResult> MarkAsRead(int notificationId)
        {
            var result = await _notificationService.MarkAsReadAsync(notificationId);
            if (!result.Success)
                return BadRequest(result.Message);
            return Ok(result.Message);
        }



        [HttpPost("mark-all-as-read")]
        [Authorize(Roles = "Admin,User")]
        public async Task<IActionResult> MarkAllAsRead([FromServices] NotificationInbox inbox, CancellationToken ct)
        {
            await inbox.MarkAllAsReadAsync(_currentUserService.UserId, ct);
            return Ok(new TaskTracker.Core.Utilities.Results.SuccessResult().Message);
        }
    }
}
