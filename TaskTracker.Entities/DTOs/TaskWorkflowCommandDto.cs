namespace TaskTracker.Entities.DTOs;

public class TaskWorkflowCommandDto
{
    [ExpectedVersion]
    public long Version { get; set; } = ExpectedVersionAttribute.Missing;
}

public sealed class ReopenTaskDto : TaskWorkflowCommandDto
{
    public string? Reason { get; set; }
}
