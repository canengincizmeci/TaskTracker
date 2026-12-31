using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract;

public interface ITaskMlFeatureExtractor
{
    IReadOnlyList<int> SupportedCheckpoints { get; }

    TaskMlFeatureExtractionResult Extract(
        TaskRequest task,
        TaskPlanningSnapshot? snapshot,
        IReadOnlyList<TaskActivity> activities,
        DateTime evaluatedAtUtc,
        int? requestedCheckpointHours = null);
}
