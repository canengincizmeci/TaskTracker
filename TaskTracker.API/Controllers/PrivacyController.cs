using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.API.Controllers;

[ApiController]
[Authorize(Roles = "Admin,User")]
[Route("api/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PrivacyController(
    IPrivacyService privacyService,
    ICurrentUserService currentUserService,
    IPersonalDataExportService? personalDataExportService = null) : ControllerBase
{
    private static string RequestLanguage => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    [HttpGet("overview")]
    public async Task<IActionResult> GetOverview(CancellationToken cancellationToken)
    {
        var result = await privacyService.GetOverviewAsync(currentUserService.UserId, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(result.Message);
    }

    [HttpGet("consents")]
    public async Task<IActionResult> GetConsents(CancellationToken cancellationToken)
    {
        var result = await privacyService.GetConsentsAsync(currentUserService.UserId, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(result.Message);
    }

    [HttpGet("consent-history")]
    public async Task<IActionResult> GetConsentHistory(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await privacyService.GetConsentHistoryAsync(
            currentUserService.UserId,
            page,
            pageSize,
            cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(result.Message);
    }

    [HttpGet("policies")]
    public async Task<IActionResult> GetPolicies(CancellationToken cancellationToken)
    {
        var result = await privacyService.GetPoliciesAsync(
            currentUserService.UserId,
            RequestLanguage,
            cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(result.Message);
    }

    [HttpGet("policies/{policyType}")]
    public async Task<IActionResult> GetPolicy(string policyType, CancellationToken cancellationToken)
    {
        var result = await privacyService.GetPolicyAsync(
            currentUserService.UserId,
            policyType,
            RequestLanguage,
            cancellationToken);

        if (!result.Success)
        {
            return result.Message == Messages.PolicyNotFoundMessage
                ? NotFound(ApiMessageLocalization.Text(result.Message))
                : BadRequest(ApiMessageLocalization.Text(result.Message));
        }

        return Ok(result.Data);
    }

    [HttpGet("data-processing")]
    public async Task<IActionResult> GetDataProcessingCategories(CancellationToken cancellationToken)
    {
        var result = await privacyService.GetDataProcessingCategoriesAsync(RequestLanguage, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(result.Message);
    }

    [HttpPost("policies/acknowledge")]
    public async Task<IActionResult> AcknowledgePolicy(
        [FromBody] AcknowledgePolicyDto dto,
        CancellationToken cancellationToken)
    {
        var result = await privacyService.AcknowledgePolicyAsync(
            currentUserService.UserId,
            dto,
            cancellationToken);

        if (!result.Success)
            return BadRequest(ApiMessageLocalization.Text(result.Message));

        return Ok(result);
    }

    [HttpPost("data-export")]
    public async Task<IActionResult> RequestPersonalDataExport(CancellationToken cancellationToken)
    {
        if (personalDataExportService is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var result = await personalDataExportService.CreateRequestAsync(currentUserService.UserId, cancellationToken);
        if (!result.Success)
        {
            if (result.Message == PersonalDataExportManager.ExportQuotaExceededMessage)
                return StatusCode(StatusCodes.Status429TooManyRequests, ApiMessageLocalization.Text(result.Message));
            return BadRequest(ApiMessageLocalization.Text(result.Message));
        }

        if (result.Message == PersonalDataExportManager.ExportAlreadyActiveMessage)
            return Ok(result.Data);

        return AcceptedAtAction(
            nameof(GetPersonalDataExport),
            new { requestId = result.Data.Id },
            result.Data);
    }

    [HttpGet("data-export")]
    public async Task<IActionResult> GetPersonalDataExports(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        if (personalDataExportService is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var result = await personalDataExportService.GetRequestsAsync(
            currentUserService.UserId, page, pageSize, cancellationToken);
        return result.Success ? Ok(result.Data) : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("data-export/{requestId:guid}")]
    public async Task<IActionResult> GetPersonalDataExport(Guid requestId, CancellationToken cancellationToken)
    {
        if (personalDataExportService is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var result = await personalDataExportService.GetRequestAsync(
            currentUserService.UserId, requestId, cancellationToken);
        if (!result.Success)
            return NotFound(ApiMessageLocalization.Text(result.Message));

        return Ok(result.Data);
    }

    [HttpPost("data-export/{requestId:guid}/cancel")]
    public async Task<IActionResult> CancelPersonalDataExport(Guid requestId, CancellationToken cancellationToken)
    {
        if (personalDataExportService is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var result = await personalDataExportService.CancelRequestAsync(
            currentUserService.UserId, requestId, cancellationToken);
        if (!result.Success)
        {
            if (result.Message == PersonalDataExportManager.ExportNotFoundMessage)
                return NotFound(ApiMessageLocalization.Text(result.Message));
            return Conflict(ApiMessageLocalization.Text(result.Message));
        }

        return Ok(result.Data);
    }

    [HttpGet("data-export/{requestId:guid}/download")]
    public async Task<IActionResult> DownloadPersonalDataExport(Guid requestId, CancellationToken cancellationToken)
    {
        if (personalDataExportService is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var result = await personalDataExportService.AuthorizeDownloadAsync(
            currentUserService.UserId, requestId, cancellationToken);
        if (!result.Success)
        {
            if (result.Message == PersonalDataExportManager.ExportNotFoundMessage)
                return NotFound(ApiMessageLocalization.Text(result.Message));
            if (result.Message == PersonalDataExportManager.ExportExpiredMessage)
                return StatusCode(StatusCodes.Status410Gone, ApiMessageLocalization.Text(result.Message));
            return Conflict(ApiMessageLocalization.Text(result.Message));
        }

        Response?.Headers.Append("X-Content-Type-Options", "nosniff");
        if (!string.IsNullOrEmpty(result.Data.Sha256))
            Response?.Headers.Append("X-Export-Sha256", result.Data.Sha256);

        return File(result.Data.Content, "application/zip", result.Data.FileName);
    }
}
