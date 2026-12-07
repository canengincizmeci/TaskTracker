namespace TaskTracker.Entities.DTOs;

public class AssignTaskDto
{
    public int AssigneeUserId { get; set; }
    [ExpectedVersion]
    public long Version { get; set; } = ExpectedVersionAttribute.Missing;
}
