using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Tests;

public class ProductAnalyticsValidationTests
{
    private static ProductAnalyticsEventInputDto CreateValidEvent(
        string eventType = "page_view",
        string stream = ProductAnalyticsTaxonomy.StreamProductAnalytics)
        => new()
        {
            EventId = Guid.NewGuid(),
            Stream = stream,
            EventType = eventType,
            SchemaVersion = ProductAnalyticsTaxonomy.CurrentSchemaVersion,
            OccurredAtUtc = DateTime.UtcNow,
            Source = "web_client",
            SessionId = "sess-123456",
            CorrelationId = "corr-123",
            Properties = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["route"] = "/tasks"
            }
        };

    [Fact]
    public void Valid_product_analytics_event_passes_validation()
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();
        var result = validator.Validate(CreateValidEvent());
        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("page_exit")]
    [InlineData("route_transition")]
    [InlineData("navigation_source")]
    [InlineData("session_duration")]
    [InlineData("feature_opened")]
    [InlineData("feature_abandoned")]
    [InlineData("search_results_returned")]
    [InlineData("search_no_results")]
    [InlineData("client_error")]
    [InlineData("page_performance")]
    public void All_g53_frontend_events_and_safe_properties_pass_validation(string eventType)
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();
        var dto = CreateValidEvent(eventType);
        dto.Properties["searchCategory"] = "workspaces";
        dto.Properties["resultCount"] = "0";
        dto.Properties["loadTimeMs"] = "120";
        Assert.True(validator.Validate(dto).IsValid);
    }

    [Fact]
    public void Schema_version_mismatch_is_rejected()
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();
        var dto = CreateValidEvent();
        dto.SchemaVersion = "pa-0.9-invalid";
        Assert.False(validator.Validate(dto).IsValid);
    }

    [Theory]
    [InlineData("email")]
    [InlineData("firstName")]
    [InlineData("lastName")]
    [InlineData("password")]
    [InlineData("token")]
    [InlineData("authorization")]
    [InlineData("title")]
    [InlineData("query")]
    [InlineData("unknownCustomKey")]
    public void Forbidden_or_unapproved_property_keys_are_rejected(string key)
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();
        var dto = CreateValidEvent();
        dto.Properties[key] = "val";

        var result = validator.Validate(dto);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Excessive_property_count_and_value_length_are_rejected()
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();

        var tooMany = CreateValidEvent();
        for (var i = 0; i <= ProductAnalyticsEventInputDtoValidator.MaxPropertyCount; i++)
        {
            tooMany.Properties[$"k{i}"] = "1";
        }
        Assert.False(validator.Validate(tooMany).IsValid);

        var tooLong = CreateValidEvent();
        tooLong.Properties["route"] = new string('a', ProductAnalyticsEventInputDtoValidator.MaxPropertyValueLength + 1);
        Assert.False(validator.Validate(tooLong).IsValid);
    }

    [Fact]
    public void Client_cannot_ingest_non_frontend_streams_or_server_sources()
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();

        var serverStream = CreateValidEvent("task_completed", ProductAnalyticsTaxonomy.StreamTaskWorkflows);
        Assert.False(validator.Validate(serverStream).IsValid);

        var securityStream = CreateValidEvent("auth_login_succeeded", ProductAnalyticsTaxonomy.StreamSecurityAudit);
        Assert.False(validator.Validate(securityStream).IsValid);

        var spoofedSource = CreateValidEvent();
        spoofedSource.Source = "api_server";
        Assert.False(validator.Validate(spoofedSource).IsValid);
    }

    [Fact]
    public void Timestamp_outside_ingestion_window_is_rejected()
    {
        var validator = new ProductAnalyticsEventInputDtoValidator();

        var tooOld = CreateValidEvent();
        tooOld.OccurredAtUtc = DateTime.UtcNow.AddHours(-25);
        Assert.False(validator.Validate(tooOld).IsValid);

        var tooFuture = CreateValidEvent();
        tooFuture.OccurredAtUtc = DateTime.UtcNow.AddMinutes(10);
        Assert.False(validator.Validate(tooFuture).IsValid);
    }

    [Fact]
    public void Batch_size_exceeding_limit_is_rejected()
    {
        var validator = new ProductAnalyticsIngestBatchDtoValidator();
        var batch = new ProductAnalyticsIngestBatchDto();
        for (var i = 0; i <= ProductAnalyticsIngestBatchDtoValidator.MaxBatchSize; i++)
        {
            batch.Events.Add(CreateValidEvent());
        }

        Assert.False(validator.Validate(batch).IsValid);
    }

    [Fact]
    public void Hmac_pseudonymization_is_deterministic_and_category_isolated()
    {
        var p1 = ProductAnalyticsTaxonomy.ComputePseudonym("secret-1", "actor", "42");
        var p2 = ProductAnalyticsTaxonomy.ComputePseudonym("secret-1", "actor", "42");
        var pOtherCategory = ProductAnalyticsTaxonomy.ComputePseudonym("secret-1", "session", "42");
        var pOtherSecret = ProductAnalyticsTaxonomy.ComputePseudonym("secret-2", "actor", "42");

        Assert.Equal(p1, p2);
        Assert.Equal(64, p1.Length);
        Assert.NotEqual(p1, pOtherCategory);
        Assert.NotEqual(p1, pOtherSecret);
        Assert.DoesNotContain("42", p1, StringComparison.Ordinal);
    }

    [Fact]
    public void Controller_endpoints_enforce_expected_authorization_roles()
    {
        var type = typeof(ProductAnalyticsController);

        var ingestAttr = type.GetMethod(nameof(ProductAnalyticsController.IngestEvents))!
            .GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal("Admin,User", ingestAttr?.Roles);

        var getConsentAttr = type.GetMethod(nameof(ProductAnalyticsController.GetConsent))!
            .GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal("Admin,User", getConsentAttr?.Roles);

        var updateConsentAttr = type.GetMethod(nameof(ProductAnalyticsController.UpdateConsent))!
            .GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal("Admin,User", updateConsentAttr?.Roles);

        var adminMethods = new[]
        {
            nameof(ProductAnalyticsController.GetAdminSummary),
            nameof(ProductAnalyticsController.GetAdminEngagement),
            nameof(ProductAnalyticsController.GetAdminFeatures),
            nameof(ProductAnalyticsController.GetAdminWorkflows),
            nameof(ProductAnalyticsController.GetAdminFunnels),
            nameof(ProductAnalyticsController.GetAdminRetention),
            nameof(ProductAnalyticsController.GetAdminPerformance),
            nameof(ProductAnalyticsController.GetAdminSecurityAudit),
            nameof(ProductAnalyticsController.GetAdminPipelineHealth)
        };
        foreach (var methodName in adminMethods)
        {
            var attr = type.GetMethod(methodName)!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.Equal("Admin", attr?.Roles);
        }
    }
}
