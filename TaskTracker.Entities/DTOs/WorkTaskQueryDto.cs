using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Entities.DTOs;

public enum WorkTaskScope
{
    All,
    Owned,
    Assigned,
    Shared
}

public enum WorkTaskDueFilter
{
    All,
    Overdue,
    Today,
    Soon,
    None
}

public enum WorkTaskSort
{
    Due,
    Priority,
    Recent,
    ReviewAge
}

public class WorkTaskQueryDto
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;
    public const int MaxOffset = 10_000;
    public const int MaxSearchLength = 200;

    public WorkTaskScope Scope { get; set; } = WorkTaskScope.All;
    public string? Search { get; set; }
    public TaskStatus? Status { get; set; }
    public TaskPriority? Priority { get; set; }
    public WorkTaskDueFilter Due { get; set; } = WorkTaskDueFilter.All;
    public WorkTaskSort Sort { get; set; } = WorkTaskSort.Due;
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = DefaultPageSize;

    public bool TryGetOffset(out int offset)
    {
        var requested = ((long)Page - 1) * PageSize;
        if (Page < 1 || PageSize is < 1 or > MaxPageSize || requested > MaxOffset)
        {
            offset = 0;
            return false;
        }
        offset = (int)requested;
        return true;
    }
}
