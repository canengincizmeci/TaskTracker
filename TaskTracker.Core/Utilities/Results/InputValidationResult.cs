using FluentValidation.Results;
using TaskTracker.Core.Extensions;

namespace TaskTracker.Core.Utilities.Results;

public interface IInputValidationResult
{
    IReadOnlyList<ValidationFailure> Failures { get; }
}

public sealed class InputValidationResult(ValidationResult validation, string? legacyMessage = null)
    : ErrorResult(legacyMessage ?? ValidationFieldError.Summary), IInputValidationResult
{
    public IReadOnlyList<ValidationFailure> Failures => validation.Errors;
}

public sealed class InputValidationResult<T>(ValidationResult validation, string? legacyMessage = null)
    : ErrorDataResult<T>(legacyMessage ?? ValidationFieldError.Summary), IInputValidationResult
{
    public IReadOnlyList<ValidationFailure> Failures => validation.Errors;
}
