namespace VoxPilot.Services;

/// <summary>Interface texts. Keys are the English texts; a missing translation falls back to English.</summary>
public static partial class UiText
{
    public static string Language { get; private set; } = "en";
    public static event Action? LanguageChanged;
    public static IReadOnlyCollection<string> TranslatedKeys => Slovenian.Keys;

    public static void SetLanguage(string? language)
    {
        string code = (language ?? "en").Split('-')[0].ToLowerInvariant() == "sl" ? "sl" : "en";
        if (code == Language) return;
        Language = code;
        LanguageChanged?.Invoke();
    }

    public static string T(string english) => T(english, Language);

    /// <summary>"Listening|page": the part after the bar only tells two meanings of the same English word apart.</summary>
    public static string T(string english, string? language) =>
        language == "sl" && Slovenian.TryGetValue(english, out string? text) ? text : english.Split('|')[0];

    public static string Quote(string text) => Language == "sl" ? $"»{text}«" : $"“{text}”";

    /// <summary>Translates a result such as "Opened Chrome", including the part that changes.</summary>
    public static string Status(string english) => Status(english, Language);

    public static string Status(string english, string? language)
    {
        if (language != "sl" || english.Length == 0) return english;
        if (Slovenian.TryGetValue(english, out string? exact)) return exact;
        foreach (var (pattern, replacement) in SlovenianStatus)
        {
            var match = pattern.Match(english);
            if (!match.Success) continue;
            string tail = match.Groups["rest"].Value;
            return match.Result(replacement).Replace("{rest}", tail.Length > 0 ? Status(tail, language) : "");
        }
        return english;
    }
}
