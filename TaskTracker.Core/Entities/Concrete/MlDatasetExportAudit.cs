namespace TaskTracker.Core.Entities.Concrete;

public class MlDatasetExportAudit : IEntity
{
    public const string DirectCsvExportType = "direct_csv_v1";

    public Guid Id { get; init; }
    public int InitiatingUserId { get; init; }
    public int? WorkspaceId { get; init; }
    public required string ExportType { get; init; }
    public bool EligibleOnly { get; init; }
    public required string SchemaVersion { get; init; }
    public required string OwnerPolicyVersion { get; init; }
    public required string CollaborativePolicyVersion { get; init; }
    public required string ConsentEpochSha256 { get; init; }
    public required string ContentSha256 { get; init; }
    public long SourceHighWatermark { get; init; }
    public int TotalRowCount { get; init; }
    public int EligibleRowCount { get; init; }
    public required string VerificationOutcome { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}
