using TaskTracker.Core.Messaging;

namespace TaskTracker.Core.Entities.Concrete;

public enum InvitationEmailDeliveryStatus { Pending, Sent, Skipped, Dead }

public sealed class BusinessOutboxMessage : IEntity
{
    public long Id { get; set; }
    public Guid EventId { get; init; }
    public string EventType { get; init; } = TaskInvitationEmailRequestedV1.RoutingKey;
    public int SchemaVersion { get; init; } = TaskInvitationEmailRequestedV1.Version;
    public int InvitationId { get; set; }
    public TaskShareInvitation Invitation { get; init; } = null!;
    public int TaskId { get; init; }
    public int InvitedUserId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime NextAttemptAtUtc { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public string? LastErrorCode { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public int DeliveryAttempt { get; set; }
    public InvitationEmailDeliveryStatus DeliveryStatus { get; set; }

    public TaskInvitationEmailRequestedV1 Envelope() =>
        new(EventId, InvitationId, TaskId, InvitedUserId, EventType, SchemaVersion, CreatedAtUtc);
}
