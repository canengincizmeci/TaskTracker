using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ProductAnalyticsController(
    IProductAnalyticsService analyticsService,
    ICurrentUserService currentUserService) : ControllerBase
{
    [HttpPost("events")]
    [Authorize(Roles = "Admin,User")]
    public async Task<IActionResult> IngestEvents(
        [FromBody] ProductAnalyticsIngestBatchDto dto,
        CancellationToken cancellationToken)
    {
        var correlationId = HttpContext?.TraceIdentifier;
        var result = await analyticsService.IngestBatchAsync(
            currentUserService.UserId,
            dto,
            correlationId,
            cancellationToken);

        return result.Success
            ? Ok(result.Data)
            : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("consent")]
    [Authorize(Roles = "Admin,User")]
    public async Task<IActionResult> GetConsent(CancellationToken cancellationToken)
    {
        var result = await analyticsService.GetConsentAsync(currentUserService.UserId, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpPut("consent")]
    [Authorize(Roles = "Admin,User")]
    public async Task<IActionResult> UpdateConsent(
        [FromBody] UpdateProductAnalyticsConsentDto dto,
        CancellationToken cancellationToken)
    {
        var result = await analyticsService.UpdateConsentAsync(currentUserService.UserId, dto, cancellationToken);
        return result.Success
            ? Ok(result.Data)
            : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/summary")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminSummary(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminSummaryAsync(from, to, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/engagement")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminEngagement(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminEngagementAsync(from, to, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/features")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminFeatures(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminFeatureAdoptionAsync(from, to, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/workflows")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminWorkflows(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminWorkflowAnalyticsAsync(from, to, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/funnels")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminFunnels(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] int windowDays = 14,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminFunnelsAsync(from, to, windowDays, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/retention")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminRetention(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminRetentionAsync(from, to, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/performance")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminPerformance(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminSystemPerformanceAsync(from, to, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/security-audit")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminSecurityAudit(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] string? eventType = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminSecurityAuditAsync(from, to, eventType, page, pageSize, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("admin/pipeline-health")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAdminPipelineHealth(CancellationToken cancellationToken = default)
    {
        var result = await analyticsService.GetAdminPipelineHealthAsync(cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }
}
