using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.DataAccess.Abstract;

public sealed class TaskMlPredictionSourceRecord
{
    public required TaskRequest Task { get; init; }
    public TaskPlanningSnapshot? Snapshot { get; init; }
    public required IReadOnlyList<TaskActivity> Activities { get; init; }
    public bool CanReadWorkflow { get; init; }
}

public interface ITaskMlPredictionDal
{
    Task<TaskMlPredictionSourceRecord?> GetTaskForPredictionAsync(int taskId, int userId, CancellationToken ct = default);
    Task<UserMlInferenceConsentEvent?> GetLatestInferenceConsentAsync(int userId, CancellationToken ct = default);
    Task AddInferenceConsentEventAsync(UserMlInferenceConsentEvent consentEvent, CancellationToken ct = default);
}
