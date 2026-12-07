using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using System.Text;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete
{
    public class NotificationManager : INotificationService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ICurrentUserService _currentUserService;
        private readonly IRealtimeNotificationService _realtimeNotificationService;
        private readonly ILogger<NotificationManager> _logger;


        public NotificationManager(IUnitOfWork unitOfWork, ICurrentUserService currentUserService, IRealtimeNotificationService realtimeNotificationService, ILogger<NotificationManager> logger)
        {
            _unitOfWork = unitOfWork;
            _currentUserService = currentUserService;
            _realtimeNotificationService = realtimeNotificationService;
            _logger = logger;
        }

        public async Task CreateTaskShareInvitationNotificationAsync(int userId, string taskTitle, string inviterUserName, int invitationId)
        {
            var notificationRepository = _unitOfWork.GetRepository<Notification>();

            var notification = new Notification
            {
                UserId = userId,
                Type = NotificationType.TaskShareInvitation,
                Title = "New Task Invitation",
                TemplateKey = "task_invitation_v1",
                TemplateTaskTitle = taskTitle,
                TemplateActorName = inviterUserName,
                Message = $"{inviterUserName} invited you to collaborate on '{taskTitle}'.",
                RelatedEntityId = invitationId,
                RedirectUrl = $"/tasks/invitations/{invitationId}",
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            };

            await notificationRepository.AddAsync(notification);

            await _unitOfWork.SaveChangesAsync();

            try
            {
                await _realtimeNotificationService.SendNotificationAsync(userId, Map(notification));
            }
            catch (Exception)
            {
                _logger.LogWarning("Realtime delivery failed for a persisted notification.");
            }

            
        }

        public Task CreateTaskNotificationAsync(int userId, NotificationType type, string title, string message,
            int taskId, string? redirectUrl = null) =>
            StoreTaskNotificationAsync(userId, type, title, message, taskId, redirectUrl);

        public Task CreateTemplatedTaskNotificationAsync(int userId, NotificationType type, string title, string message,
            int taskId, string templateKey, string taskTitle, int? revision = null, string? redirectUrl = null) =>
            StoreTaskNotificationAsync(userId, type, title, message, taskId, redirectUrl, templateKey, taskTitle, revision);

        private async Task StoreTaskNotificationAsync(int userId, NotificationType type, string title, string message,
            int taskId, string? redirectUrl, string? templateKey = null, string? taskTitle = null, int? revision = null)
        {
            var notification = new Notification
            {
                UserId = userId,
                Type = type,
                Title = title,
                Message = message,
                TemplateKey = templateKey,
                TemplateTaskTitle = taskTitle,
                TemplateRevision = revision,
                RelatedEntityId = taskId,
                RedirectUrl = redirectUrl ?? $"/tasks/task-detail/{taskId}",
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            };
            await _unitOfWork.GetRepository<Notification>().AddAsync(notification);
            await _unitOfWork.SaveChangesAsync();
            try
            {
                await _realtimeNotificationService.SendNotificationAsync(userId, Map(notification));
            }
            catch (Exception)
            {
                _logger.LogWarning("Realtime delivery failed for a persisted notification.");
            }
        }

        internal static NotificationDto Map(Notification notification) => new()
        {
            Id = notification.Id,
            UserId = notification.UserId,
            Type = notification.Type,
            Title = notification.Title,
            Message = notification.Message,
            TemplateKey = notification.TemplateKey,
            TemplateTaskTitle = notification.TemplateTaskTitle,
            TemplateActorName = notification.TemplateActorName,
            TemplateRevision = notification.TemplateRevision,
            IsRead = notification.IsRead,
            RelatedEntityId = notification.RelatedEntityId,
            RedirectUrl = notification.RedirectUrl,
            CreatedAt = notification.CreatedAt,
            ReadAt = notification.ReadAt
        };

        public async Task<IDataResult<List<NotificationDto>>> GetNotificationsForUserAsync(int userId)
        {
            var notificationRepository = _unitOfWork.GetRepository<Notification>();

            var notifications = await notificationRepository.GetAllAsync(n => n.UserId == userId);

            var notificationDtos = notifications.OrderByDescending(n => n.CreatedAt)
                .Select(Map)
                .ToList();

            return new SuccessDataResult<List<NotificationDto>>(notificationDtos);
        }


        public async Task<IResult> MarkAsReadAsync(int notificationId)
        {
            var notificationRepository = _unitOfWork.GetRepository<Notification>();
            var notification = await notificationRepository.GetAsync(n => n.Id == notificationId && n.UserId == _currentUserService.UserId);

            if (notification is null)
            {
                return new ErrorResult(Messages.NotificationNotFound);
            }

            notification.IsRead = true;
            notification.ReadAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();

            return new SuccessResult();
        }

        public async Task<IResult> MarkAllAsReadAsync()
        {
            var notificationRepository = _unitOfWork.GetRepository<Notification>();
            var unreadNotifications = await notificationRepository.GetAllAsync(nt =>
                nt.UserId == _currentUserService.UserId && !nt.IsRead);
            var readAt = DateTime.UtcNow;

            foreach (var notification in unreadNotifications)
            {
                notification.IsRead = true;
                notification.ReadAt = readAt;
            }

            await _unitOfWork.SaveChangesAsync();
            return new SuccessResult();
        }
    }
}
