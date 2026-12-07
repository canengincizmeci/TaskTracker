using TaskTracker.Core.Entities.Concrete;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.DataAccess.Abstract;

public sealed class TaskPlanningRevisionProvenance
{
    public required int RevisionNumber { get; init; }
    public required DateTime ChangedAt { get; init; }
}

public sealed class TaskMlDatasetSourceRecord
{
    public required int TaskId { get; init; }
    public required TaskStatus Status { get; init; }
    public required bool Activity { get; init; }
    public required DateTime CreatedAt { get; init; }
    public DateTime? DeletedAt { get; init; }
    public TaskPlanningSnapshot? Snapshot { get; init; }
    public required IReadOnlyList<TaskActivity> Activities { get; init; }
    public required IReadOnlyList<TaskPlanningRevisionProvenance> RevisionProvenance { get; init; }
}

public sealed class TaskMlDatasetAuthorizedSnapshot
{
    public required List<TaskMlDatasetSourceRecord> Records { get; init; }
    public required string ConsentEpochSha256 { get; init; }
    public required long SourceHighWatermark { get; init; }
    public bool BudgetExceeded { get; init; }
    public bool LockTimedOut { get; init; }
}

public sealed class TaskMlDatasetExportAuditWrite
{
    public required Guid ExportId { get; init; }
    public required string ExportType { get; init; }
    public required bool EligibleOnly { get; init; }
    public required string SchemaVersion { get; init; }
    public required string OwnerPolicyVersion { get; init; }
    public required string CollaborativePolicyVersion { get; init; }
    public required string ConsentEpochSha256 { get; init; }
    public required string ContentSha256 { get; init; }
    public required long SourceHighWatermark { get; init; }
    public required int TotalRowCount { get; init; }
    public required int EligibleRowCount { get; init; }
    public required string VerificationOutcome { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
}

public interface ITaskMlDatasetDal
{
    // Null means the authorized dataset exceeds the bounded query budget.
    Task<List<TaskMlDatasetSourceRecord>?> GetAuthorizedRecordsAsync(int userId, int? workspaceId = null,
        CancellationToken ct = default);
    Task<TaskMlDatasetAuthorizedSnapshot> GetAuthorizedSnapshotAsync(int userId, int? workspaceId = null,
        CancellationToken ct = default);
    Task<TaskMlDatasetAuthorizedSnapshot> ExecuteLockedExportAsync(int userId, int? workspaceId,
        Func<TaskMlDatasetAuthorizedSnapshot, TaskMlDatasetExportAuditWrite> buildAndAudit,
        CancellationToken ct = default);
    Task<TaskPlanningSnapshot?> GetSnapshotAsync(int taskId, CancellationToken ct = default);
}
