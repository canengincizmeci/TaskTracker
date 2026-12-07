using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract;

public interface IPersonalDataExportService
{
    Task<IDataResult<PersonalDataExportRequestDto>> CreateRequestAsync(int userId, CancellationToken cancellationToken = default);
    Task<IDataResult<PersonalDataExportHistoryPageDto>> GetRequestsAsync(int userId, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default);
    Task<IDataResult<PersonalDataExportRequestDto>> GetRequestAsync(int userId, Guid requestId, CancellationToken cancellationToken = default);
    Task<IDataResult<PersonalDataExportRequestDto>> CancelRequestAsync(int userId, Guid requestId, CancellationToken cancellationToken = default);
    Task<IDataResult<PersonalDataExportDownloadDto>> AuthorizeDownloadAsync(int userId, Guid requestId, CancellationToken cancellationToken = default);
}
