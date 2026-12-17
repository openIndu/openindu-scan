using System.Globalization;
using System.Text.Json;

namespace OpenIndu.Scan.Core;

/// <summary>Loads the UI language catalog selected by the application configuration.</summary>
public static class Strings
{
    public static readonly string[] SupportedLanguages = ["zh-CN", "en"];
    public static string Language { get; private set; } = "zh-CN";

    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static Dictionary<string, string> _active = new(StringComparer.Ordinal);

    // Catalog JSON files ship beside the executable in the language directory.
    internal static readonly Dictionary<string, string> English = LoadCatalog("en");
    internal static readonly Dictionary<string, string> Chinese = LoadCatalog("zh-CN");

    static Strings() => Use("zh-CN");

    public static string Normalize(string? language) =>
        string.Equals(language?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh-CN";

    public static bool IsEnglish(AppConfig config) => Normalize(config.Language) == "en";

    public static CultureInfo FormatCulture => Language == "en" ? EnglishCulture : CultureInfo.CurrentCulture;

    public static void Use(string? language)
    {
        Language = Normalize(language);
        _active = Language == "en" ? English : Chinese;
    }

    public static string Tr(string zh) =>
        _active.TryGetValue(zh, out var translation) && translation.Length > 0 ? translation : zh;

    public static string TrF(string zhTemplate, params object?[]? args) =>
        args is { Length: > 0 } ? string.Format(FormatCulture, Tr(zhTemplate), args) : Tr(zhTemplate);

    private static Dictionary<string, string> LoadCatalog(string language)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "language", $"{language}.json");
        if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
