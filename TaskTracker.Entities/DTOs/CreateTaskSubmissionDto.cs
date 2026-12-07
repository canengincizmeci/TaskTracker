namespace TaskTracker.Entities.DTOs;

public class CreateTaskSubmissionDto
{
    [ExpectedVersion]
    public long Version { get; set; } = ExpectedVersionAttribute.Missing;
    public string? Content { get; set; }
}
