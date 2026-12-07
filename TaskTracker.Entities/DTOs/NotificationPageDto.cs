namespace TaskTracker.Entities.DTOs;

public sealed record NotificationPageDto(IReadOnlyList<NotificationDto> Items, int? NextBeforeId);
