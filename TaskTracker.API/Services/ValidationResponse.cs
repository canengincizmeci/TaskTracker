using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using TaskTracker.Core.Extensions;

namespace TaskTracker.API.Services;

internal static class ValidationResponse
{
    public static IActionResult InvalidModelState(ActionContext context) => BadRequest(context.HttpContext,
        context.ModelState.SelectMany(entry => entry.Value!.Errors.Select(error =>
            Failure(ModelField(entry.Key),
                error.ErrorMessage is "required" or "version_required" ? error.ErrorMessage : "invalid_value"))));

    public static IActionResult BadRequest(HttpContext? context, string field, string code) =>
        BadRequest(context, [Failure(field, code)]);

    public static IActionResult BadRequest(HttpContext? context, IEnumerable<ValidationFailure> failures) =>
        new BadRequestObjectResult(ValidationErrorDetails.Create(context, failures));

    private static ValidationFailure Failure(string field, string code) => new(field, "") { ErrorCode = code };

    private static string ModelField(string key)
    {
        var field = key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key;
        return field.Length == 0 ? "Request" : char.ToUpperInvariant(field[0]) + field[1..];
    }
}
