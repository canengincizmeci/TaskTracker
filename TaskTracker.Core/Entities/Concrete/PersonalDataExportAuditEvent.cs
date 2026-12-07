namespace TaskTracker.Core.Entities.Concrete;

/// <summary>An immutable audit record for personal data export lifecycle and download authorization events.</summary>
public class PersonalDataExportAuditEvent : IEntity
{
    public const string EventRequested = "requested";
    public const string EventProcessingStarted = "processing_started";
    public const string EventCompleted = "completed";
    public const string EventFailed = "failed";
    public const string EventDownloadAuthorized = "download_authorized";
    public const string EventDownloadDenied = "download_denied";
    public const string EventExpired = "expired";
    public const string EventCancelled = "cancelled";

    public const int MaxEventTypeLength = 32;
    public const int MaxDetailCodeLength = 64;

    public long Id { get; init; }
    public Guid ExportRequestId { get; init; }
    public PersonalDataExportRequest ExportRequest { get; init; } = null!;
    public int ActorUserId { get; init; }
    public required string EventType { get; init; }
    public string? DetailCode { get; init; }
    public DateTime OccurredAtUtc { get; init; }
}
