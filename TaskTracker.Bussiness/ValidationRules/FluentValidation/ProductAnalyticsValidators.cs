using FluentValidation;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation;

public sealed class ProductAnalyticsEventInputDtoValidator : AbstractValidator<ProductAnalyticsEventInputDto>
{
    public const int MaxPropertyCount = 15;
    public const int MaxPropertyValueLength = 128;

    public ProductAnalyticsEventInputDtoValidator()
    {
        RuleFor(x => x.EventId)
            .NotEmpty()
            .WithMessage("EventId must be a non-empty UUID.");

        RuleFor(x => x.SchemaVersion)
            .Equal(ProductAnalyticsTaxonomy.CurrentSchemaVersion)
            .WithMessage("Unsupported product analytics schema version.");

        RuleFor(x => x.Stream)
            .Must(s => ProductAnalyticsTaxonomy.FrontendIngestibleStreams.Contains(s))
            .WithMessage("Event stream is not allowed for client ingestion.");

        RuleFor(x => x.EventType)
            .NotEmpty()
            .Must((dto, eventType) =>
                ProductAnalyticsTaxonomy.EventStreamMap.TryGetValue(eventType, out var expectedStream) &&
                string.Equals(expectedStream, dto.Stream, StringComparison.Ordinal))
            .WithMessage("Unsupported or mismatched product analytics event type.");

        RuleFor(x => x.Source)
            .Equal("web_client")
            .WithMessage("Client ingestion source must be web_client.");

        RuleFor(x => x.OccurredAtUtc)
            .Must(ts =>
            {
                var now = DateTime.UtcNow;
                return ts >= now.AddHours(-24) && ts <= now.AddMinutes(5);
            })
            .WithMessage("Event timestamp is outside the allowed ingestion window.");

        RuleFor(x => x.SessionId)
            .MaximumLength(64)
            .When(x => x.SessionId is not null);

        RuleFor(x => x.CorrelationId)
            .MaximumLength(64)
            .When(x => x.CorrelationId is not null);

        RuleFor(x => x.Properties)
            .NotNull()
            .Must(props => props.Count <= MaxPropertyCount)
            .WithMessage("Too many event properties.")
            .Must(props => props.Keys.All(k => !ProductAnalyticsTaxonomy.ForbiddenPropertyKeys.Contains(k)))
            .WithMessage("Forbidden personal or secret property key detected.")
            .Must(props => props.Keys.All(k => ProductAnalyticsTaxonomy.AllowedPropertyKeys.Contains(k)))
            .WithMessage("Event contains an unapproved property key.")
            .Must(props => props.Values.All(v => v is null || v.Length <= MaxPropertyValueLength))
            .WithMessage("Event property value exceeds maximum length.");
    }
}

public sealed class ProductAnalyticsIngestBatchDtoValidator : AbstractValidator<ProductAnalyticsIngestBatchDto>
{
    public const int MaxBatchSize = 25;

    public ProductAnalyticsIngestBatchDtoValidator()
    {
        RuleFor(x => x.Events)
            .NotEmpty()
            .WithMessage("At least one analytics event is required.")
            .Must(events => events.Count <= MaxBatchSize)
            .WithMessage("Analytics batch size cannot exceed 25 events.");

        RuleForEach(x => x.Events).SetValidator(new ProductAnalyticsEventInputDtoValidator());
    }
}

public sealed class UpdateProductAnalyticsConsentDtoValidator : AbstractValidator<UpdateProductAnalyticsConsentDto>
{
    public UpdateProductAnalyticsConsentDtoValidator()
    {
        RuleFor(x => x.PolicyVersion)
            .NotEmpty()
            .Equal(UserProductAnalyticsConsentEvent.CurrentPolicyVersion)
            .WithMessage("Policy version does not match the current active policy version.");
    }
}
