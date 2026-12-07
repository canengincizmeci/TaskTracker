namespace TaskTracker.Core.Messaging;

public sealed record TaskInvitationEmailRequestedV1(Guid EventId, int InvitationId, int TaskId,
    int InvitedUserId, string EventType, int SchemaVersion, DateTime OccurredAtUtc)
{
    public const string RoutingKey = "task.invitation.email.requested.v1";
    public const int Version = 1;
}
