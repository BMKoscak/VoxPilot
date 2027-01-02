using System.Text.RegularExpressions;
using VoxPilot.Core;
using VoxPilot.Models;

namespace VoxPilot.Services;

/// <summary>Finds the app someone means: by nickname, by name in several languages, or by sound.</summary>
public static class AppMatcher
{
    /// <param name="allowSoundAlike">Also accept names that only sound alike ("krom" → Chrome, "spotifaj" → Spotify).
    /// Only for explicit "open X" / "close X", never for bare phrases.</param>
    public static DiscoveredApp? Find(IReadOnlyCollection<DiscoveredApp> apps, string spokenQuery, bool allowSoundAlike = false)
    {
        var exact = ByName(apps, spokenQuery);
        if (exact != null || !allowSoundAlike) return exact;
        return BySound(apps, spokenQuery);
    }

    private static readonly Dictionary<string, string> SpokenAppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google"] = "chrome", ["gugl"] = "chrome", ["google chrome"] = "chrome", ["krom"] = "chrome", ["kroma"] = "chrome", ["chroma"] = "chrome",
        ["worda"] = "word", ["vord"] = "word", ["excela"] = "excel", ["eksel"] = "excel", ["ekscel"] = "excel",
        ["powerpointa"] = "powerpoint", ["paverpoint"] = "powerpoint", ["spotifyja"] = "spotify", ["spotifaj"] = "spotify",
        ["discorda"] = "discord", ["diskord"] = "discord", ["teamse"] = "teams", ["tims"] = "teams", ["edga"] = "edge", ["edž"] = "edge",
        ["fajerfoks"] = "firefox", ["firefoxa"] = "firefox", ["kalkulatorja"] = "calculator", ["beležnice"] = "notepad",
        ["pribeležnice"] = "notepad", ["pribeleznice"] = "notepad", ["beleznice"] = "notepad",
        ["raziskovalca"] = "file explorer", ["nastavitev"] = "windows settings", ["outlooka"] = "outlook", ["autluk"] = "outlook"
    };

    private static DiscoveredApp? BySound(IReadOnlyCollection<DiscoveredApp> apps, string spokenQuery)
    {
        string q = SpeechText.Normalize(spokenQuery);
        if (q.Length < 3 || q.Split(' ').Length > 3) return null;
        if (SpokenAppAliases.TryGetValue(q, out var alias))
        {
            var viaAlias = ByName(apps, alias);
            if (viaAlias != null) return viaAlias;
        }

        string qKey = FuzzyPhrase.Key(q);
        // Slovenian case endings on app names ("Chroma", "Spotifyja", "Worda").
        string qKeyBase = Regex.Replace(qKey, @"(?:ja|a|e|u|om)$", "");
        DiscoveredApp? best = null;
        double bestScore = 0;
        foreach (var app in apps)
        {
            var names = new List<string> { SpeechText.Normalize(app.Name) };
            names.AddRange(SpeechText.Normalize(app.Name).Split(' ').Where(w => w.Length >= 3));
            if (!string.IsNullOrWhiteSpace(app.CustomNicknames))
                names.AddRange(app.CustomNicknames.Split(',', ';', '|').Select(SpeechText.Normalize).Where(s => s.Length >= 3));

            foreach (var n in names)
            {
                string nk = FuzzyPhrase.Key(n);
                if (nk.Length < 3) continue;
                foreach (var k in new[] { qKey, qKeyBase })
                {
                    if (k.Length < 3 || Math.Abs(k.Length - nk.Length) > Math.Max(2, nk.Length / 3)) continue;
                    double sc = k == nk ? 1.0 : 1.0 - (double)FuzzyPhrase.Levenshtein(k, nk) / Math.Max(k.Length, nk.Length);
                    if (sc > bestScore) { bestScore = sc; best = app; }
                }
            }
        }
        return bestScore >= 0.74 ? best : null;
    }

    private static DiscoveredApp? ByName(IReadOnlyCollection<DiscoveredApp> apps, string spokenQuery)
    {
        string q = SpeechText.Normalize(spokenQuery);
        if (string.IsNullOrWhiteSpace(q)) return null;

        // Built-in multilingual synonyms -> English canonical
        var multiSynonyms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bloc de notas"] = "notepad", ["beležnica"] = "notepad", ["beležnico"] = "notepad", ["beleznico"] = "notepad",
            ["beležnice"] = "notepad", ["beleznice"] = "notepad", ["блокнот"] = "notepad",
            ["calculadora"] = "calculator", ["rechner"] = "calculator", ["taschenrechner"] = "calculator", ["kalkulator"] = "calculator", ["калькулятор"] = "calculator",
            ["explorador"] = "file explorer", ["raziskovalec"] = "file explorer", ["проводник"] = "file explorer", ["files"] = "file explorer", ["explorer"] = "file explorer",
            ["nastavitve"] = "windows settings", ["einstellungen"] = "windows settings", ["configuración"] = "windows settings", ["settings"] = "windows settings",
            ["brskalnik"] = "edge", ["browser"] = "edge"
        };
        if (multiSynonyms.TryGetValue(q, out var mapped))
        {
            q = mapped;
        }

        // Pass 1: Exact match on any custom user Voice Nickname!
        foreach (var app in apps)
        {
            if (string.IsNullOrWhiteSpace(app.CustomNicknames)) continue;
            var aliases = app.CustomNicknames.Split(',', ';', '|')
                .Select(SpeechText.Normalize)
                .Where(s => s.Length > 0);
            foreach (var alias in aliases)
            {
                if (alias == q) return app;
            }
        }

        // Pass 2: Substring match on custom user Voice Nickname
        foreach (var app in apps)
        {
            if (string.IsNullOrWhiteSpace(app.CustomNicknames)) continue;
            var aliases = app.CustomNicknames.Split(',', ';', '|')
                .Select(SpeechText.Normalize)
                .Where(s => s.Length >= 2);
            foreach (var alias in aliases)
            {
                if (q.Contains(alias) || alias.Contains(q)) return app;
            }
        }

        // Pass 3: Exact normalized app name match
        foreach (var app in apps)
        {
            if (SpeechText.Normalize(app.Name) == q) return app;
        }

        // Pass 4: Scored token & prefix match
        DiscoveredApp? best = null;
        int bestScore = 0;
        var qTokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        foreach (var app in apps)
        {
            string normName = SpeechText.Normalize(app.Name);
            int score = 0;
            if (normName.StartsWith(q)) score += 90;
            else if (normName.Contains($" {q}") || normName.Contains(q)) score += 65;

            foreach (var qt in qTokens)
            {
                if (qt.Length < 2) continue;
                if (normName.Split(' ').Any(w => w == qt)) score += 45;
                else if (normName.Contains(qt)) score += 20;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = app;
            }
        }

        return bestScore >= 40 ? best : null;
    }
}
