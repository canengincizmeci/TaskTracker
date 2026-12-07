using System.Globalization;

namespace TaskTracker.Core.Localization;

public static class ApplicationLanguage
{
    public const string English = "en";
    public const string Turkish = "tr";

    public static string? Normalize(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale) || locale.Length > 35 || locale.Contains('_')) return null;
        try
        {
            var language = CultureInfo.GetCultureInfo(locale.Trim()).TwoLetterISOLanguageName;
            return language is English or Turkish ? language : null;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    public static bool IsTurkish(string? locale) => Normalize(locale) == Turkish;
}
