namespace TaskTracker.Core.Entities.Concrete;

/// <summary>Tracks a durable, user-scoped personal data export (DSAR) request and its archive lifecycle.</summary>
public class PersonalDataExportRequest : IEntity
{
    public const string StatusPending = "Pending";
    public const string StatusProcessing = "Processing";
    public const string StatusReady = "Ready";
    public const string StatusFailed = "Failed";
    public const string StatusExpired = "Expired";
    public const string StatusCancelled = "Cancelled";

    public const string CurrentSchemaVersion = "dsar-export-1.0";

    public const int MaxStatusLength = 24;
    public const int MaxSchemaVersionLength = 32;
    public const int MaxLeaseOwnerLength = 128;
    public const int MaxFailureCodeLength = 64;
    public const int MaxStorageKeyLength = 64;
    public const int MaxSha256Length = 64;

    public Guid Id { get; init; }
    public int UserId { get; init; }
    public User User { get; init; } = null!;
    public required string Status { get; set; }
    public required string SchemaVersion { get; init; }
    public DateTime RequestedAtUtc { get; init; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAtUtc { get; set; }
    public string? FailureCode { get; set; }
    public string? StorageKey { get; set; }
    public long? ArchiveSizeBytes { get; set; }
    public string? ArchiveSha256 { get; set; }
    public long Version { get; set; }
}
