using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.DataAccess.Abstract;
using TaskTracker.Entities.DTOs;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;

namespace TaskTracker.Bussiness.Concrete;

public class WorkDashboardManager(
    ITaskRequestDal taskRequestDal,
    ICurrentUserService currentUserService) : IWorkDashboardService
{
    public async Task<IDataResult<WorkDashboardSummaryDto>> GetSummaryAsync()
    {
        var nowUtc = DateTime.UtcNow;
        var summary = await taskRequestDal.GetWorkDashboardSummaryAsync(
            currentUserService.UserId,
            DateOnly.FromDateTime(nowUtc),
            nowUtc);

        return new SuccessDataResult<WorkDashboardSummaryDto>(summary);
    }

    public async Task<IDataResult<PagedWorkTasksDto>> GetTasksAsync(WorkTaskQueryDto query)
    {
        var validation = InputValidators.WorkQuery.Validate(query);
        if (!validation.IsValid) return new InputValidationResult<PagedWorkTasksDto>(validation);

        query.Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var page = await taskRequestDal.GetWorkTasksAsync(currentUserService.UserId, query, todayUtc);
        return new SuccessDataResult<PagedWorkTasksDto>(page);
    }
}
