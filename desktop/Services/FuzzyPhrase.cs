using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace VoxPilot.Services;

/// <summary>
/// Sound-alike matching for spoken phrases. Whisper splits, merges and misspells words when people speak
/// fast or unclearly ("zbudi se" → "Zbudise", "za vihek", "krom", "spotifaj"), so phrases are compared by a
/// phonetic key that ignores spaces, diacritics, doubled letters and letters that sound alike.
/// </summary>
public static class FuzzyPhrase
{
    /// <summary>Phonetic key: lowercase, no spaces/diacritics, similar sounds merged, doubled letters collapsed.</summary>
    public static string Key(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = RemoveDiacritics(text.ToLowerInvariant());
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        s = sb.ToString();

        // Spelling ↔ sound (English and Slovenian spellings of the same sounds).
        s = s.Replace("sch", "s").Replace("ph", "f").Replace("th", "t").Replace("ck", "k").Replace("ch", "k")
             .Replace("qu", "kv").Replace("dj", "j")
             // English spelled the way it sounds to a Slovenian ear: "daun" = down, "skrol" = scroll, "klik" = click.
             .Replace("ow", "au").Replace("ou", "au").Replace("ea", "i").Replace("ee", "i").Replace("oo", "u")
             .Replace("c", "k");

        sb.Clear();
        char prev = '\0';
        foreach (char ch in s)
        {
            char c = ch switch
            {
                'w' => 'v',
                'y' => 'i',
                'q' => 'k',
                'x' => 'k',
                'g' => 'k',     // voiced/unvoiced pairs are what Whisper confuses most
                'b' => 'p',
                'd' => 't',
                'z' => 's',
                _ => ch
            };
            if (c == prev) continue;
            sb.Append(c);
            prev = c;
        }
        return sb.ToString();
    }

    /// <summary>Similarity [0..1] of two phrases by phonetic key.</summary>
    public static double Similar(string a, string b)
    {
        string ka = Key(a), kb = Key(b);
        if (ka.Length == 0 || kb.Length == 0) return 0;
        if (ka == kb) return 1.0;
        return 1.0 - (double)Levenshtein(ka, kb) / Math.Max(ka.Length, kb.Length);
    }

    /// <summary>
    /// Finds a phrase inside an utterance spoken in natural flow ("ej zbudi se prosim", "ok zbudise in odpri chrome").
    /// Looks at word windows starting within the first <paramref name="maxLeadWords"/> words.
    /// Returns the index of the first word AFTER the match, or -1.
    /// </summary>
    public static int FindPhrase(IReadOnlyList<string> words, string phrase, double threshold, int maxLeadWords = 3)
    {
        string pk = Key(phrase);
        if (pk.Length == 0 || words.Count == 0) return -1;
        int phraseWords = Math.Max(1, phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);

        int bestEnd = -1;
        double best = 0;
        for (int start = 0; start <= Math.Min(maxLeadWords, words.Count - 1); start++)
        {
            // The phrase may come out as fewer words ("zbudise") or more ("z budi se").
            for (int len = 1; len <= phraseWords + 2 && start + len <= words.Count; len++)
            {
                string wk = Key(string.Join("", words.Skip(start).Take(len)));
                if (wk.Length == 0) continue;
                if (Math.Abs(wk.Length - pk.Length) > Math.Max(2, pk.Length / 3)) continue;
                double sc = wk == pk ? 1.0 : 1.0 - (double)Levenshtein(wk, pk) / Math.Max(wk.Length, pk.Length);
                // Prefer earlier, then longer exact-ish matches.
                if (sc > best + 1e-9) { best = sc; bestEnd = start + len; }
            }
            if (best >= 0.999) break;
        }
        return best >= threshold ? bestEnd : -1;
    }

    /// <summary>Best match for a single (possibly misheard) word from a vocabulary, or null.</summary>
    public static string? BestWord(string word, IEnumerable<string> vocabulary, double threshold)
    {
        string wk = Key(word);
        if (wk.Length < 3) return null;
        string? best = null;
        double bestScore = 0;
        foreach (var v in vocabulary)
        {
            string vk = Key(v);
            if (Math.Abs(vk.Length - wk.Length) > Math.Max(2, vk.Length / 3)) continue;
            double sc = vk == wk ? 1.0 : 1.0 - (double)Levenshtein(wk, vk) / Math.Max(wk.Length, vk.Length);
            if (sc > bestScore) { bestScore = sc; best = v; }
        }
        return bestScore >= threshold ? best : null;
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    public static string RemoveDiacritics(string s)
    {
        var norm = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (char c in norm)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
