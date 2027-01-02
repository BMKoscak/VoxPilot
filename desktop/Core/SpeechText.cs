using System.Text;

namespace VoxPilot.Core;

/// <summary>Text helpers shared by command matching, app lookup and wake phrase detection.</summary>
public static class SpeechText
{
    /// <summary>Lowercase, punctuation to spaces, single spaces.</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Normalized Levenshtein similarity in [0..1].</summary>
    public static double Similarity(string a, string b)
    {
        if (a == b) return 1.0;
        if (a.Length == 0 || b.Length == 0) return 0.0;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            }
        }
        return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }

    /// <summary>
    /// English or Slovenian? Used for engines that return text without a language tag (Parakeet).
    /// Returns "sl", "en", or null when the text gives no clear hint.
    /// </summary>
    public static string? GuessEnglishOrSlovenian(string? text)
    {
        string n = Normalize(text);
        if (n.Length == 0) return null;
        if (n.IndexOfAny(['č', 'š', 'ž']) >= 0) return "sl";
        int sl = 0, en = 0;
        foreach (string w in n.Split(' '))
        {
            if (SlovenianHints.Contains(w)) sl++;
            else if (EnglishHints.Contains(w)) en++;
        }
        if (sl == en) return null;
        return sl > en ? "sl" : "en";
    }

    private static readonly HashSet<string> SlovenianHints =
    [
        "odpri", "zapri", "zbudi", "pojdi", "spat", "klikni", "pomakni", "premakni", "nazaj", "naprej", "dol", "gor",
        "levo", "desno", "okno", "zavihek", "zavihke", "nov", "nova", "novo", "prosim", "koliko", "ura", "je", "in", "na", "za", "se",
        "kopiraj", "prilepi", "razveljavi", "shrani", "izberi", "glasneje", "danes", "jutri", "kaj", "kje", "kdaj", "dan",
        "vreme", "opomni", "me", "nastavi", "minut", "sem", "si", "ni", "da", "ne", "hvala", "pritisni", "ugasni",
    ];

    private static readonly HashSet<string> EnglishHints =
    [
        "open", "close", "wake", "up", "down", "scroll", "click", "the", "a", "an", "to", "go", "back", "window", "tab", "new",
        "please", "what", "is", "it", "time", "and", "of", "for", "search", "show", "hide", "copy", "paste", "undo", "save",
        "volume", "mute", "next", "previous", "take", "screenshot", "minimize", "maximize", "snap", "set", "remind", "timer",
        "hey", "pilot", "stop", "start", "sleep", "standby", "this", "that", "i", "you", "my", "are", "was", "with", "on",
    ];
}
