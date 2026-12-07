using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract;

public interface IPrivacyService
{
    Task<IDataResult<PrivacyOverviewDto>> GetOverviewAsync(int userId, CancellationToken cancellationToken = default);
    Task<IDataResult<PrivacyConsentOverviewDto>> GetConsentsAsync(int userId, CancellationToken cancellationToken = default);
    Task<IDataResult<PrivacyConsentHistoryPageDto>> GetConsentHistoryAsync(int userId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default);
    Task<IDataResult<IReadOnlyList<PrivacyPolicyDocumentDto>>> GetPoliciesAsync(int userId, string? language = null, CancellationToken cancellationToken = default);
    Task<IDataResult<PrivacyPolicyDocumentDto>> GetPolicyAsync(int userId, string policyType, string? language = null, CancellationToken cancellationToken = default);
    Task<IDataResult<IReadOnlyList<PrivacyDataProcessingCategoryDto>>> GetDataProcessingCategoriesAsync(string? language = null, CancellationToken cancellationToken = default);
    Task<IDataResult<PolicyAcknowledgmentResultDto>> AcknowledgePolicyAsync(int userId, AcknowledgePolicyDto dto, CancellationToken cancellationToken = default);
}
