using System;
using System.Text.RegularExpressions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using System.Globalization;
using System.Text.Json.Serialization;
using TaskTracker.Core.Localization;

namespace TaskTracker.Core.Extensions
{
    public class ValidationErrorDetails:ErrorDetails
    {
        [JsonPropertyName("Errors")] public IReadOnlyList<ValidationFieldError> Errors { get; init; } = [];

        public static ValidationErrorDetails Create(HttpContext? context, IEnumerable<ValidationFailure> failures)
        {
            var turkish = ApplicationLanguage.IsTurkish(context?.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name
                ?? CultureInfo.CurrentUICulture.Name);
            return new ValidationErrorDetails
            {
                StatusCode = StatusCodes.Status400BadRequest,
                Code = "validation_failed",
                Message = turkish ? "İstek geçersiz alanlar içeriyor." : ValidationFieldError.Summary,
                Errors = failures.Select(ValidationFieldError.FromFailure)
                    .Select(error => turkish ? error with { ErrorMessage = error.TurkishMessage() } : error)
                    .Distinct().ToArray()
            };
        }
    }

    public sealed record ValidationFieldError(
        [property: JsonPropertyName("PropertyName")] string PropertyName,
        [property: JsonPropertyName("ErrorMessage")] string ErrorMessage,
        [property: JsonPropertyName("ErrorCode")] string ErrorCode)
    {
        public const string Summary = "The request contains invalid fields.";
        private static readonly Regex FieldPath = new(@"\A[A-Za-z_]\w*(?:\.\w+|\[\d+\])*\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        public static ValidationFieldError FromFailure(ValidationFailure failure)
        {
            // Field paths come from rule definitions. Messages, codes and metadata can contain input.
            var field = failure.PropertyName is { Length: > 0 and <= 128 } path && FieldPath.IsMatch(path)
                ? path : "Request";
            var (code, message) = (failure.ErrorCode, field) switch
            {
                ("EqualValidator" or "fields_do_not_match", "ConfirmNewPassword") =>
                    ("fields_do_not_match", "The passwords must match."),
                ("MustValidator" or "password_length", "Password" or "NewPassword") =>
                    ("password_length", "Password must be between 12 and 128 characters."),
                ("MustValidator", "CurrentPassword") => ("required", "Current password is required."),
                ("MustValidator" or "invalid_email" or "EmailValidator" or "AspNetCoreCompatibleEmailValidator", "Email") =>
                    ("invalid_email", "A valid email address up to 200 characters is required."),
                ("MustValidator" or "invalid_username", "UserName") =>
                    ("invalid_username", "Username must contain 1 to 50 characters and no control characters."),
                ("NotNullValidator" or "NotEmptyValidator" or "required", _) =>
                    ("required", "This field is required."),
                ("MaximumLengthValidator" or "max_length", _) =>
                    ("max_length", "This field exceeds the maximum length."),
                ("MinimumLengthValidator" or "min_length", _) =>
                    ("min_length", "This field is too short."),
                ("MustValidator" or "invalid_value", "DueDate") =>
                    ("invalid_value", "Due date must be today or later."),
                ("EnumValidator" or "invalid_value", "Priority") =>
                    ("invalid_value", "Choose a valid priority."),
                ("EnumValidator" or "invalid_value", "Status") =>
                    ("invalid_value", "Choose a valid status."),
                ("date_out_of_range", _) => ("date_out_of_range", "Choose a due date within the supported range."),
                ("page_out_of_range", _) => ("page_out_of_range", "The requested page is beyond the available search window."),
                ("unsupported_characters", _) => ("unsupported_characters", "This field contains unsupported characters."),
                ("version_required", _) => ("version_required", "A nonnegative version is required."),
                (_, _) => ("invalid_value", "This field has an invalid value.")
            };
            return new ValidationFieldError(field, message, code);
        }

        public string TurkishMessage() => ErrorCode switch
        {
            "fields_do_not_match" => "Parolalar eşleşmelidir.",
            "password_length" => "Parola 12 ile 128 karakter arasında olmalıdır.",
            "invalid_email" => "En fazla 200 karakterlik geçerli bir e-posta adresi girin.",
            "invalid_username" => "Kullanıcı adı 1 ile 50 karakter arasında olmalı ve denetim karakteri içermemelidir.",
            "required" when PropertyName == "CurrentPassword" => "Mevcut parola zorunludur.",
            "required" => "Bu alan zorunludur.",
            "max_length" => "Bu alan en fazla izin verilen uzunluğu aşıyor.",
            "min_length" => "Bu alan çok kısa.",
            "date_out_of_range" => "Desteklenen aralıkta bir teslim tarihi seçin.",
            "page_out_of_range" => "İstenen sayfa arama sınırını aşıyor.",
            "unsupported_characters" => "Bu alan desteklenmeyen karakterler içeriyor.",
            "version_required" => "Sıfır veya daha büyük bir sürüm gereklidir.",
            "invalid_value" when PropertyName == "DueDate" => "Teslim tarihi bugün veya daha sonrası olmalıdır.",
            "invalid_value" when PropertyName == "Priority" => "Geçerli bir öncelik seçin.",
            "invalid_value" when PropertyName == "Status" => "Geçerli bir durum seçin.",
            _ => "Bu alanın değeri geçersiz."
        };

        public static ValidationException CreateException(IEnumerable<ValidationFailure> errors) =>
            new(Summary, errors.Select(FromFailure).Select(error =>
                new ValidationFailure(error.PropertyName, error.ErrorMessage) { ErrorCode = error.ErrorCode }).ToArray());
    }
}
