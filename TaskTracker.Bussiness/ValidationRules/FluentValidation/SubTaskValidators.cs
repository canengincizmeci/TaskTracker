using FluentValidation;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation;

internal static class SubTaskValidators
{
    internal static readonly IValidator<CreateSubTaskDto> Details = new DetailsValidator();
    internal static readonly IValidator<SubTaskCommandDto> Command = new CommandValidator();
    internal static readonly IValidator<AssignSubTaskDto> Assignment = new AssignmentValidator();
    internal static readonly IValidator<CreateSubTaskSubmissionDto> Submission = new SubmissionValidator();
    internal static readonly IValidator<ReviewSubTaskSubmissionDto> Review = new ReviewValidator();
    internal static readonly IValidator<UpdateSubTaskParticipationConsentDto> ParticipationConsent = new ParticipationConsentValidator();

    private sealed class DetailsValidator : AbstractValidator<CreateSubTaskDto>
    {
        public DetailsValidator()
        {
            RuleFor(x => (string?)x.Title).PersistedText(RequestText.SubTaskTitleMax, 1);
            RuleFor(x => (string?)x.Description).PersistedText(RequestText.SubTaskDescriptionMax, 1);
            RuleFor(x => x.Priority).IsInEnum();
            RuleFor(x => x.UtcOffsetMinutes).InclusiveBetween(TaskCalendar.MinOffsetMinutes, TaskCalendar.MaxOffsetMinutes);
        }
    }

    private sealed class CommandValidator : AbstractValidator<SubTaskCommandDto>
    {
        public CommandValidator() => RuleFor(x => x.Version).GreaterThanOrEqualTo(0)
            .WithErrorCode("version_required")
            .WithMessage("A nonnegative subtask version is required.");
    }

    private sealed class AssignmentValidator : AbstractValidator<AssignSubTaskDto>
    {
        public AssignmentValidator() => RuleFor(x => x.AssigneeUserId).GreaterThan(0);
    }

    private sealed class SubmissionValidator : AbstractValidator<CreateSubTaskSubmissionDto>
    {
        public SubmissionValidator() => RuleFor(x => (string?)x.Content).PersistedText(RequestText.SubmissionMax, 1);
    }

    private sealed class ReviewValidator : AbstractValidator<ReviewSubTaskSubmissionDto>
    {
        public ReviewValidator()
        {
            RuleFor(x => x.Decision).IsInEnum();
            RuleFor(x => x.Feedback).PersistedText(RequestText.ReviewFeedbackMax);
            RuleFor(x => x.Feedback).NotEmpty().When(x => x.Decision == TaskReviewDecision.ChangesRequested)
                .WithMessage("Changes requested requires nonblank feedback.");
        }
    }

    private sealed class ParticipationConsentValidator : AbstractValidator<UpdateSubTaskParticipationConsentDto>
    {
        public ParticipationConsentValidator()
        {
            RuleFor(x => x.Granted).NotNull()
                .WithErrorCode("required")
                .WithMessage("A participation consent decision is required.");
            RuleFor(x => x.Version).GreaterThanOrEqualTo(0).When(x => x.Version.HasValue)
                .WithErrorCode("version_required")
                .WithMessage("A nonnegative subtask version is required.");
            RuleFor(x => x.AssignmentId).GreaterThan(0).When(x => x.AssignmentId.HasValue)
                .WithErrorCode("invalid_value")
                .WithMessage("Resource identifiers must be positive.");
            RuleFor(x => x.PolicyVersion).MaximumLength(SubTaskParticipationConsentEvent.MaxPolicyVersionLength)
                .When(x => x.PolicyVersion is not null);
        }
    }
}
