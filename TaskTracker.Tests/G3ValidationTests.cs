using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Extensions;
using TaskTracker.Core.Utilities.Security.Cryptography;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Tests;

public class G3ValidationTests
{
    private static void Invalid(FluentValidation.Results.ValidationResult result, string field) =>
        Assert.Contains(result.Errors, failure => failure.PropertyName == field);

    [Fact]
    public void Business_request_validators_cover_each_new_shape()
    {
        Invalid(InputValidators.CreateWorkspace.Validate(new() { Name = "\u0085 " }), "Name");
        Invalid(InputValidators.RenameWorkspace.Validate(new() { Name = new string('x', 151) }), "Name");
        Invalid(InputValidators.WorkspaceInvitation.Validate(new() { Username = " " }), "Username");
        Invalid(InputValidators.TaskInvitation.Validate(new() { Username = "user" }), "Permission");
        Invalid(InputValidators.InvitationResponse.Validate(new() { Accept = false, ResponseMessage = new string('x', 1001) }), "ResponseMessage");
        Invalid(InputValidators.ParticipantPermission.Validate(new()), "Permission");
        Invalid(InputValidators.WorkspaceRoleChange.Validate(new()), "Role");
        Invalid(InputValidators.TaskSubmission.Validate(new()), "Content");
        Invalid(InputValidators.AssignTask.Validate(new()), "AssigneeUserId");
        Invalid(InputValidators.DiscussionMessage.Validate(new() { Content = " \t" }), "Content");
        Invalid(InputValidators.TaskReview.Validate(new()), "Decision");
        Invalid(InputValidators.TaskReopen.Validate(new() { Reason = new string('x', 1001) }), "Reason");
        Invalid(InputValidators.SubTaskAssignments.Validate(new() { UserIds = [3, 3] }), "UserIds");
        Invalid(InputValidators.WorkQuery.Validate(new() { Page = 102, PageSize = 100 }), "Page");
    }

    [Theory]
    [InlineData("İ", 1)]
    [InlineData("I\u0307", 2)]
    [InlineData("🙂", 2)]
    [InlineData(" \u0085İ\t", 1)]
    public void Business_counts_trimmed_utf16_units_without_truncating(string value, int units)
    {
        Assert.Equal(units, value.Trim().Length);
        Assert.True(RequestText.IsStorable(value));
        var eighty = string.Concat(Enumerable.Repeat(value.Trim(), 80));
        Assert.Equal(eighty.Length <= RequestText.NameMax, InputValidators.CreateWorkspace.Validate(new() { Name = eighty }).IsValid);
    }

    [Fact]
    public void Persisted_text_validation_rejects_unrepresentable_input()
    {
        var result = InputValidators.DiscussionMessage.Validate(new() { Content = "Not\0allowed" });
        Assert.Contains(result.Errors, error => error.PropertyName == "Content" && error.ErrorCode == "unsupported_characters");
        Assert.False(RequestText.IsStorable("\ud800"));
    }

    [Theory]
    [InlineData("012345", true)]
    [InlineData("12345", false)]
    [InlineData("１２３４５６", false)]
    [InlineData(null, false)]
    public void Verification_code_shape_is_shared_across_authentication_flows(string? value, bool valid) =>
        Assert.Equal(valid, CodeGenerator.IsSixDigitCode(value));

    [Fact]
    public void Register_and_task_validators_apply_the_minimum_to_normalized_text()
    {
        var registration = new UserForRegisterDto { Email = "valid@example.test", UserName = "user",
            Password = "TestExamplePassword", FirstName = "\u0085 \t", LastName = "Soyadı" };
        Assert.Contains(new UserForRegisterDtoValidator().Validate(registration).Errors,
            error => error.PropertyName == "FirstName" && error.ErrorCode == "required");
        var task = new TaskRequestCreateDto { Title = "  İş ", Description = "Description", Category = "Test" };
        Assert.Contains(new TaskRequestCreateDtoValidator().Validate(task).Errors,
            error => error.PropertyName == "Title" && error.ErrorCode == "min_length");
    }
    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"Accept\":null}", false)]
    [InlineData("{\"Accept\":false}", true)]
    [InlineData("{\"Accept\":true}", true)]
    public void Invitation_binding_requires_an_explicit_boolean(string json, bool valid)
    {
        var dto = JsonSerializer.Deserialize<RespondToTaskInvitationDto>(json)!;
        Assert.Equal(valid, Validator.TryValidateObject(dto, new ValidationContext(dto), [], true));
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"Version\":-1}", false)]
    [InlineData("{\"Version\":0}", true)]
    [InlineData("{\"Version\":1}", true)]
    public void Expected_version_distinguishes_an_omitted_value_from_zero(string json, bool valid)
    {
        var dto = JsonSerializer.Deserialize<ReopenTaskDto>(json)!;
        Assert.Equal(valid, Validator.TryValidateObject(dto, new ValidationContext(dto), [], true));
    }

    [Theory]
    [InlineData(-720)]
    [InlineData(840)]
    public void Planning_validation_matches_the_supported_calendar_range(int offset)
    {
        var dto = new WorkspaceTaskCreateDto { Title = "Task", Description = "Description", Category = "Test", UtcOffsetMinutes = offset };
        var validator = new WorkspaceTaskCreateDtoValidator();
        dto.DueDate = DateOnly.MaxValue;
        Assert.Contains(validator.Validate(dto).Errors, failure => failure.ErrorCode == "date_out_of_range");
        dto.DueDate = TaskPlanningSnapshot.LastRepresentableDueDate;
        Assert.True(validator.Validate(dto).IsValid);
        Assert.NotEqual(default, TaskPlanningSnapshot.ComputeOriginalDueAtUtc(dto.DueDate.Value, offset));
    }

    [Theory]
    [InlineData("en", "The request contains invalid fields.")]
    [InlineData("tr", "İstek geçersiz alanlar içeriyor.")]
    public void Validation_envelope_uses_localized_messages_and_safe_codes(string language, string summary)
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(new RequestCulture(language), null));
        var details = ValidationErrorDetails.Create(context, [new ValidationFailure("Accept", "private failure") { ErrorCode = "required" }]);
        Assert.Equal(400, details.StatusCode);
        Assert.Equal("validation_failed", details.Code);
        Assert.Equal(summary, details.Message);
        Assert.Equal("required", Assert.Single(details.Errors).ErrorCode);
        Assert.DoesNotContain("private failure", details.ToString());
    }

    [Fact]
    public void Binding_and_business_use_the_same_wire_contract()
    {
        var http = new DefaultHttpContext();
        var model = new ModelStateDictionary();
        model.AddModelError("$.accept", "Private binder details");
        var response = Assert.IsType<BadRequestObjectResult>(ValidationResponse.InvalidModelState(
            new ActionContext(http, new RouteData(), new ActionDescriptor(), model)));
        var error = Assert.IsType<ValidationErrorDetails>(response.Value);
        Assert.Equal("Accept", Assert.Single(error.Errors).PropertyName);
        var parsed = JsonSerializer.SerializeToElement(error, JsonSerializerOptions.Web);
        Assert.Equal("validation_failed", parsed.GetProperty("Code").GetString());
        Assert.Equal("invalid_value", parsed.GetProperty("Errors")[0].GetProperty("ErrorCode").GetString());
        Assert.DoesNotContain("Private binder details", parsed.GetRawText());
    }
}
