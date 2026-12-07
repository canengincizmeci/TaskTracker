using FluentValidation;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation;

public sealed class AcknowledgePolicyDtoValidator : AbstractValidator<AcknowledgePolicyDto>
{
    public AcknowledgePolicyDtoValidator()
    {
        RuleFor(x => x.PolicyType)
            .NotEmpty()
            .WithMessage("Policy type is required.")
            .Must(type => PrivacyPolicyCatalog.GetCurrentVersion(type) is not null)
            .WithMessage("Unsupported policy type.");

        RuleFor(x => x.PolicyVersion)
            .NotEmpty()
            .WithMessage("Policy version is required.")
            .Must((dto, version) =>
            {
                var expected = PrivacyPolicyCatalog.GetCurrentVersion(dto.PolicyType);
                return expected is not null && string.Equals(version?.Trim(), expected, StringComparison.Ordinal);
            })
            .WithMessage("Policy version does not match the current active policy version.");
    }
}
