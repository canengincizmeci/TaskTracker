using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract;

public interface IProductAnalyticsService
{
    Task<IDataResult<ProductAnalyticsConsentDto>> GetConsentAsync(int userId, CancellationToken cancellationToken = default);
    Task<IDataResult<ProductAnalyticsConsentDto>> UpdateConsentAsync(int userId, UpdateProductAnalyticsConsentDto dto, CancellationToken cancellationToken = default);
    Task<IDataResult<ProductAnalyticsIngestResultDto>> IngestBatchAsync(int userId, ProductAnalyticsIngestBatchDto dto, string? correlationId = null, CancellationToken cancellationToken = default);
    Task EmitAuthoritativeAsync(string eventType, int? actorUserId, string? correlationId, IReadOnlyDictionary<string, string?>? properties = null, CancellationToken cancellationToken = default);
    Task EmitSessionEndedAsync(int userId, Guid sessionId, string outcome, CancellationToken cancellationToken = default);
    Task<IDataResult<ProductAnalyticsAdminSummaryDto>> GetAdminSummaryAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminEngagementAnalyticsDto>> GetAdminEngagementAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminFeatureAdoptionDto>> GetAdminFeatureAdoptionAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminWorkflowAnalyticsDto>> GetAdminWorkflowAnalyticsAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminFunnelsDto>> GetAdminFunnelsAsync(DateTime? fromUtc = null, DateTime? toUtc = null, int windowDays = 14, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminRetentionDto>> GetAdminRetentionAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminSystemPerformanceDto>> GetAdminSystemPerformanceAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminSecurityAuditDto>> GetAdminSecurityAuditAsync(DateTime? fromUtc = null, DateTime? toUtc = null, string? eventType = null, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default);
    Task<IDataResult<AdminPipelineHealthDto>> GetAdminPipelineHealthAsync(CancellationToken cancellationToken = default);
}
