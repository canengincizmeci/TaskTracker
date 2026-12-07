using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.Entities.DTOs;

public class ReviewTaskSubmissionDto
{
    [ExpectedVersion]
    public long Version { get; set; } = ExpectedVersionAttribute.Missing;
    public TaskReviewDecision Decision { get; set; }
    public string? Feedback { get; set; }
}
