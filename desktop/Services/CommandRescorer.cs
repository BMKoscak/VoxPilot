using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VoxPilot.Models;

namespace VoxPilot.Services;

/// <summary>
/// Second opinion for unclear commands. Whisper's free transcript of a short Slovenian command is often
/// misspelled beyond what text matching can repair ("Povijče glasnost", "Od prijoutob"). For such
/// transcripts the closest known command phrases are scored against the audio itself; when one fits the audio
/// about as well as the free transcript and clearly better than the other candidates, it replaces the text.
/// </summary>
public static class CommandRescorer
{
    /// <summary>Natural spoken forms of the commands VoxPilot understands, per language.</summary>
    public static readonly (string Text, string Lang)[] BuiltInPhrases = Build(
        ("sl", new[]
        {
            "Zbudi se.", "Pojdi spat.", "Zapri zavihek.", "Zapri vse zavihke.", "Odpri nov zavihek.", "Nov zavihek.",
            "Naslednji zavihek.", "Prejšnji zavihek.", "Zapri okno.", "Zapri aplikacijo.", "Zapri program.",
            "Pomakni dol.", "Pomakni gor.", "Pojdi nazaj.", "Pojdi naprej.", "Nazaj.", "Naprej.", "Osveži stran.",
            "Klikni na prvo povezavo.", "Klikni na drugo povezavo.", "Klikni na tretjo povezavo.", "Odpri prvi rezultat.",
            "Odpri drugi rezultat.", "Pokaži številke.", "Pokaži mrežo.", "Skrij številke.", "Klikni.", "Dvojni klik.",
            "Desni klik.", "Pritisni enter.", "Pomanjšaj okno.", "Povečaj okno.", "Pokaži namizje.", "Preklopi okno.",
            "Kopiraj.", "Prilepi.", "Izreži.", "Razveljavi.", "Shrani.", "Izberi vse.", "Izbriši besedo.", "Nova vrstica.",
            "Nov odstavek.", "Povečaj glasnost.", "Zmanjšaj glasnost.", "Glasneje.", "Tišje.", "Utišaj zvok.",
            "Naslednja pesem.", "Prejšnja pesem.", "Naredi posnetek zaslona.", "Naredi fotografijo.", "Premakni miško gor.",
            "Premakni miško dol.", "Premakni miško levo.", "Premakni miško desno.", "Koliko je ura?", "Kateri dan je danes?",
            "Kakšno je vreme?", "Približaj.", "Oddalji.", "Zakleni računalnik.", "Odpri Chrome.", "Odpri Word.",
            "Odpri Excel.", "Odpri YouTube.", "Odpri Spotify.", "Odpri beležnico.", "Odpri raziskovalec.",
            "Odpri nastavitve.", "Zapri Chrome.", "Na vrh strani.", "Na dno strani.",
        }),
        ("en", new[]
        {
            "Wake up.", "Go to sleep.", "Close tab.", "Close all tabs.", "Open a new tab.", "New tab.", "Next tab.",
            "Previous tab.", "Close window.", "Close app.", "Scroll down.", "Scroll up.", "Go back.", "Go forward.",
            "Refresh the page.", "Click the first link.", "Click the second link.", "Open the first result.",
            "Show numbers.", "Show grid.", "Hide numbers.", "Click.", "Double click.", "Right click.", "Press enter.",
            "Minimize.", "Maximize.", "Show desktop.", "Switch window.", "Copy.", "Paste.", "Cut.", "Undo.", "Save.",
            "Select all.", "Delete word.", "New line.", "New paragraph.", "Volume up.", "Volume down.", "Mute.",
            "Next song.", "Previous song.", "Take a screenshot.", "Take a photo.", "Move the mouse up.",
            "Move the mouse down.", "Move the mouse left.", "Move the mouse right.", "What time is it?",
            "What's the date today?", "What's the weather?", "Zoom in.", "Zoom out.", "Lock the computer.",
            "Open Chrome.", "Open Word.", "Open Excel.", "Open YouTube.", "Open Spotify.", "Open Notepad.",
            "Open File Explorer.", "Open settings.", "Go to the top.", "Go to the bottom.",
        }));

    private static (string, string)[] Build(params (string lang, string[] phrases)[] groups) =>
        groups.SelectMany(g => g.phrases.Select(p => (p, g.lang))).ToArray();

    private static readonly HashSet<string> BuiltInKeys =
        new(BuiltInPhrases.Select(p => FuzzyPhrase.Key(p.Text)));

    /// <summary>
    /// Whether a transcript should get a second opinion. Clear commands and longer sentences (dictation,
    /// questions, search queries) are left alone, so this costs nothing for them.
    /// </summary>
    /// <param name="payloadResolves">For "open X" / "close app named X": true when X is a real app or site.</param>
    public static bool ShouldRescore(string text, ListeningState state, bool textFieldFocused, Func<string, bool>? payloadResolves = null)
    {
        string norm = NativeOsController.NormalizeText(text ?? "");
        if (string.IsNullOrWhiteSpace(norm)) return false;
        int words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (words > (textFieldFocused ? 3 : 6)) return false;
        if (BuiltInKeys.Contains(FuzzyPhrase.Key(norm))) return false;
        if (state == ListeningState.Standby) return true;

        if (CommandCanonicalizer.IsExactCommand(norm))
        {
            string canon = CommandCanonicalizer.Canonicalize(norm, allowFuzzy: false);
            foreach (var prefix in new[] { "open ", "close app named " })
            {
                if (canon.StartsWith(prefix, StringComparison.Ordinal))
                    return payloadResolves != null && !payloadResolves(canon[prefix.Length..]);
            }
            return canon.StartsWith("focus ", StringComparison.Ordinal) || canon.StartsWith("click ", StringComparison.Ordinal) && !canon.StartsWith("click link", StringComparison.Ordinal);
        }
        return true;
    }

    /// <summary>The phrases that sound closest to the transcript (both languages), plus the wake phrases in standby.</summary>
    public static List<(string Text, string Lang)> Preselect(string text, ListeningState state, AppConfig config, int k = 8)
    {
        string key = FuzzyPhrase.Key(NativeOsController.NormalizeText(text ?? ""));
        IEnumerable<(string Text, string Lang)> pool = BuiltInPhrases;
        if (state == ListeningState.Standby)
        {
            var wake = new List<(string, string)> { ("Zbudi se.", "sl"), ("Wake up.", "en"), ("Hey pilot.", "en") };
            foreach (var w in config.WakePhrases ?? new List<string>())
            {
                string? lang = GuessLang(w);
                if (lang != null) wake.Add((w, lang));
            }
            return wake.DistinctBy(w => FuzzyPhrase.Key(w.Item1)).ToList();
        }
        foreach (var s in config.StandbyPhrases ?? new List<string>())
        {
            string? lang = GuessLang(s);
            if (lang != null) pool = pool.Append((s, lang));
        }
        return pool
            .DistinctBy(p => FuzzyPhrase.Key(p.Text))
            .Select(p => (p, score: FuzzyPhrase.Similar(key, FuzzyPhrase.Key(p.Text))))
            .OrderByDescending(x => x.score)
            .Take(k)
            .Select(x => x.p)
            .ToList();
    }

    /// <summary>
    /// Picks a candidate when the audio supports it: close to the free transcript's own score (it is the
    /// greedy best, so always a bit higher), not implausible in absolute terms and clearly ahead of the runner-up.
    /// </summary>
    public static string? Decide(CandidateScores? scores, bool textFieldFocused, out string reason)
    {
        reason = "";
        if (scores == null || scores.Ranked.Count == 0) { reason = "no scores"; return null; }
        var best = scores.Ranked[0];
        double second = scores.Ranked.Count > 1 ? scores.Ranked[1].Score : double.NegativeInfinity;
        double gapToTranscript = scores.TranscriptScore - best.Score;
        double lead = best.Score - second;
        double maxGap = textFieldFocused ? 0.5 : 0.95;
        double minLead = textFieldFocused ? 1.0 : 0.6;
        reason = $"best \"{best.Text}\" {best.Score:0.00}, transcript {scores.TranscriptScore:0.00}, runner-up {second:0.00}, {scores.Ms}ms";
        if (best.Score < -2.2) return null;
        if (gapToTranscript > maxGap) return null;
        if (lead < minLead) return null;
        return best.Text;
    }

    /// <summary>Full second-opinion step; returns the text to act on (the original when nothing better fits).</summary>
    public static async Task<string> ImproveAsync(LocalWhisperClient client, string text, ListeningState state, AppConfig config,
        bool textFieldFocused, Func<string, bool>? payloadResolves = null)
    {
        if (!ShouldRescore(text, state, textFieldFocused, payloadResolves)) return text;
        try
        {
            var cands = Preselect(text, state, config);
            var scores = await client.ScoreCandidatesAsync(cands);
            string? pick = Decide(scores, textFieldFocused, out string reason);
            RecognitionLog.Write($"  rescore: {(pick != null ? $"\"{text}\" → \"{pick}\"" : "kept transcript")} ({reason})");
            return pick ?? text;
        }
        catch (Exception ex)
        {
            RecognitionLog.Write($"  rescore failed: {ex.Message}");
            return text;
        }
    }

    private static string? GuessLang(string phrase)
    {
        string p = (phrase ?? "").ToLowerInvariant();
        if (p.Length == 0) return null;
        if (p.IndexOfAny(new[] { 'č', 'š', 'ž' }) >= 0 || p.Contains("zbudi") || p.Contains("pojdi") || p.Contains("spat")) return "sl";
        if (p.All(c => c < 128)) return "en";
        return null;
    }
}
