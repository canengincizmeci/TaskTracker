namespace TaskTracker.API.Services;

internal static class AttachmentMessages
{
    public static string TooLarge(string fileName) => ApiMessageLocalization.IsTurkish
        ? $"'{fileName}' dosyası belirlenen boyut sınırını aşıyor."
        : $"'{fileName}' exceeds the configured file size limit.";

    public static string TypeNotAllowed(string fileName) => ApiMessageLocalization.IsTurkish
        ? $"'{fileName}' dosyasının türüne izin verilmiyor."
        : $"The file type for '{fileName}' is not allowed.";

    public static string ExtensionMismatch(string fileName) => ApiMessageLocalization.IsTurkish
        ? $"'{fileName}' dosyasının içeriği uzantısıyla eşleşmiyor."
        : $"The content of '{fileName}' does not match its extension.";

    public static string RejectedByScanner(string fileName) => ApiMessageLocalization.IsTurkish
        ? $"'{fileName}' dosyası güvenlik taramasında reddedildi."
        : $"'{fileName}' was rejected by the configured security scanner.";

    public static string SubmissionFileLimit(int max) => ApiMessageLocalization.IsTurkish
        ? $"Teslim başına en fazla {max} dosya ekleyin."
        : $"Attach at most {max} files per submission.";

    public static string DiscussionFileLimit(int max) => ApiMessageLocalization.IsTurkish
        ? $"Mesaj başına en fazla {max} dosya gönderin."
        : $"Send at most {max} files per message.";
}
