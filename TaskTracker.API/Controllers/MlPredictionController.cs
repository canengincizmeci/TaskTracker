using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.API.Controllers;

[ApiController]
[Authorize(Roles = "Admin,User")]
[Route("api/ml-predictions")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MlPredictionController(
    ITaskMlPredictionService predictionService,
    ICurrentUserService currentUserService) : ControllerBase
{
    [HttpGet("consent")]
    public async Task<IActionResult> GetConsent(CancellationToken ct = default)
    {
        var result = await predictionService.GetInferenceConsentAsync(currentUserService.UserId, ct);
        return result.Success
            ? Ok(result.Data)
            : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpPut("consent")]
    public async Task<IActionResult> UpdateConsent(
        [FromBody] UpdateMlInferenceConsentDto dto,
        CancellationToken ct = default)
    {
        var result = await predictionService.UpdateInferenceConsentAsync(currentUserService.UserId, dto, ct);
        return result.Success
            ? Ok(result.Data)
            : BadRequest(ApiMessageLocalization.Text(result.Message));
    }

    [HttpGet("tasks/{taskId:int}")]
    public async Task<IActionResult> PredictTask(
        int taskId,
        [FromQuery] int? checkpointHours = null,
        CancellationToken ct = default)
    {
        var outcome = await predictionService.PredictTaskAsync(
            taskId,
            currentUserService.UserId,
            checkpointHours,
            ct);

        return outcome.Kind switch
        {
            TaskMlPredictionOutcomeKind.Success => Ok(outcome.Data),
            TaskMlPredictionOutcomeKind.InvalidRequest => BadRequest(new
            {
                code = outcome.ErrorCode,
                message = outcome.Message
            }),
            TaskMlPredictionOutcomeKind.NotFound => NotFound(new
            {
                code = outcome.ErrorCode,
                message = outcome.Message
            }),
            TaskMlPredictionOutcomeKind.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = outcome.ErrorCode,
                message = outcome.Message
            }),
            TaskMlPredictionOutcomeKind.ConsentRequired => StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = outcome.ErrorCode,
                policyVersion = outcome.PolicyVersion,
                message = outcome.Message
            }),
            TaskMlPredictionOutcomeKind.IneligibleTask => UnprocessableEntity(new
            {
                code = outcome.ErrorCode,
                failureReason = outcome.FailureReason?.ToString(),
                message = outcome.Message
            }),
            TaskMlPredictionOutcomeKind.UpstreamInvalidResponse => StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = outcome.ErrorCode,
                message = outcome.Message
            }),
            _ => StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = outcome.ErrorCode,
                failureKind = outcome.ClientFailureKind?.ToString(),
                message = outcome.Message
            })
        };
    }
}
