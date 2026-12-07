using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Tests;

public class PrivacyValidationTests
{
    private static UserForRegisterDto ValidRegistration() => new()
    {
        Email = "privacy.user@example.test",
        UserName = "privacy-user",
        FirstName = "Privacy",
        LastName = "Tester",
        Password = "ValidLongPassword123!",
        AcceptTerms = true,
        TermsVersion = UserPolicyAcknowledgment.CurrentTermsVersion,
        AcceptPrivacyNotice = true,
        PrivacyNoticeVersion = UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion
    };

    [Fact]
    public void Registration_validator_accepts_valid_terms_and_privacy_acknowledgments()
    {
        var result = new UserForRegisterDtoValidator().Validate(ValidRegistration());
        Assert.True(result.IsValid);
    }

    [Fact]
    public void Registration_validator_rejects_missing_terms_acceptance()
    {
        var dto = ValidRegistration();
        dto.AcceptTerms = false;

        var result = new UserForRegisterDtoValidator().Validate(dto);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage == "You must accept the current Terms of Service to register.");
    }

    [Fact]
    public void Registration_validator_rejects_outdated_terms_version()
    {
        var dto = ValidRegistration();
        dto.TermsVersion = "terms-0.9";

        var result = new UserForRegisterDtoValidator().Validate(dto);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage == "You must accept the current Terms of Service to register.");
    }

    [Fact]
    public void Registration_validator_rejects_missing_privacy_notice_acknowledgment()
    {
        var dto = ValidRegistration();
        dto.AcceptPrivacyNotice = false;

        var result = new UserForRegisterDtoValidator().Validate(dto);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage == "You must acknowledge the current Privacy Notice to register.");
    }

    [Fact]
    public void Registration_validator_rejects_outdated_privacy_notice_version()
    {
        var dto = ValidRegistration();
        dto.PrivacyNoticeVersion = "privacy-0.1";

        var result = new UserForRegisterDtoValidator().Validate(dto);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage == "You must acknowledge the current Privacy Notice to register.");
    }

    [Theory]
    [InlineData(UserPolicyAcknowledgment.PolicyTermsOfService, UserPolicyAcknowledgment.CurrentTermsVersion, true)]
    [InlineData(UserPolicyAcknowledgment.PolicyPrivacyNotice, UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion, true)]
    [InlineData(UserPolicyAcknowledgment.PolicyMlDataUsage, UserPolicyAcknowledgment.CurrentMlPolicyVersion, true)]
    [InlineData("unknown_policy", "1.0", false)]
    [InlineData(UserPolicyAcknowledgment.PolicyTermsOfService, "terms-0.9", false)]
    [InlineData(UserPolicyAcknowledgment.PolicyPrivacyNotice, "", false)]
    public void Acknowledge_policy_validator_checks_supported_type_and_current_version(
        string policyType,
        string policyVersion,
        bool expectedValid)
    {
        var result = new AcknowledgePolicyDtoValidator().Validate(new AcknowledgePolicyDto
        {
            PolicyType = policyType,
            PolicyVersion = policyVersion
        });

        Assert.Equal(expectedValid, result.IsValid);
    }
}
