using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using VoxPilot.Core;

namespace VoxPilot.Services;

/// <summary>
/// Turns what the user actually says ("zapri ta zavihek", "close this tab please", "klikni na prvo povezavo",
/// "premakni miško malo levo") into one canonical English command ("close tab", "click link 1",
/// "move mouse left 60") that <see cref="SmartVoiceBrain"/> executes.
///
/// Input must already be <see cref="SpeechText.Normalize"/>-ed (lowercase, no punctuation).
/// Also repairs small mishearings of known commands with fuzzy matching.
/// </summary>
public static class CommandCanonicalizer
{
    private const string Num =
        @"(\d+|one|two|three|four|five|six|seven|eight|nine|ten|first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|" +
        @"en|ena|eno|enega|dva|dve|dveh|tri|treh|štiri|stiri|pet|šest|sest|sedem|osem|devet|deset|" +
        @"prvi|prva|prvo|prvega|drugi|druga|drugo|drugega|tretji|tretja|tretjo|tretjega|četrti|cetrti|četrta|četrto|cetrto|" +
        @"peti|peta|peto|šesti|šesta|šesto|sedmi|sedma|sedmo|osmi|osma|osmo|deveti|deveta|deveto|deseti|deseta|deseto)";

    private const string Mouse = @"(?:the\s+)?(?:mouse|cursor|pointer|miško|misko|miška|miska|kazalec|kazalca|kurzor)";

    private static readonly (Regex re, string replacement)[] Rules = BuildRules();

    private static (Regex, string)[] BuildRules()
    {
        var r = new List<(string, string)>
        {
            // ---------- modes & overlays
            (@"^(?:način narekovanja|nacin narekovanja|narekovanje|samo narek|način nareka|vklopi narek)$", "dictation mode"),
            (@"^(?:ukazni način|ukazni nacin|samo ukazi|način ukazov|nacin ukazov)$", "command mode"),
            (@"^(?:pametni način|pametni nacin|samodejni način|samodejni nacin)$", "smart mode"),
            (@"^(?:pokaži|pokazi|prikaži|prikazi)\s+(?:številke|stevilke|številk)$|^(?:številke|stevilke)$", "show numbers"),
            (@"^(?:pokaži|pokazi|prikaži|prikazi)\s+(?:mrežo|mrezo|mreža|mreza)$|^(?:mreža|mreza)$", "show grid"),
            (@"^(?:skrij|zapri|odstrani)\s+(?:številke|stevilke|mrežo|mrezo)$|^skrij$", "hide"),
            (@"^(?:hide|close|remove)\s+(?:the\s+)?(?:numbers|grid|overlay)$", "hide"),

            // ---------- tabs (must come before "close app")
            (@"^(?:close|shut)\s+(?:the\s+|this\s+|current\s+|that\s+)?tab$", "close tab"),
            (@"^(?:close|shut)\s+(?:all\s+)?(?:of\s+)?(?:the\s+|these\s+|my\s+)?tabs$", "close all tabs"),
            (@"^(?:close|shut)\s+" + Num + @"\s+tabs?$", "close $1 tabs"),
            (@"^(?:zapri|zaprite|zapre)\s+(?:ta\s+|trenutni\s+|tale\s+)?zavihek$", "close tab"),
            (@"^(?:zapri|zaprite)\s+(?:vse\s+)?zavihke$", "close all tabs"),
            (@"^(?:zapri|zaprite)\s+" + Num + @"\s+zavih(?:ek|ka|ke|kov)$", "close $1 tabs"),
            (@"^(?:odpri\s+)?(?:nov|novi)\s+zavihek$|^odpri zavihek$", "new tab"),
            (@"^(?:open\s+)?(?:a\s+)?new\s+tab$|^open a? ?tab$", "new tab"),
            (@"^(?:naslednji|desni)\s+zavihek$|^(?:go to\s+)?(?:the\s+)?next tab$", "next tab"),
            (@"^(?:prejšnji|prejsnji|levi)\s+zavihek$|^(?:go to\s+)?(?:the\s+)?(?:previous|last) tab$", "previous tab"),
            (@"^(?:ponovno odpri|obnovi|vrni)\s+(?:zaprti\s+)?zavihek$|^(?:reopen|restore)\s+(?:the\s+)?(?:closed\s+|last\s+)?tab$", "reopen tab"),

            // ---------- close app / window
            (@"^(?:zapri|zaprite|ugasni|končaj|koncaj)\s+(?:to\s+|ta\s+|tole\s+|trenutno\s+|trenutni\s+|aktivno\s+|aktivni\s+)?(?:aplikacijo|aplikacija|app|program|okno)$", "close app"),
            (@"^(?:zapri|ugasni)\s+(?:to|tole|ga|jo)$|^zapri$", "close app"),
            (@"^(?:close|quit|exit|kill|shut down|shut)\s+(?:the\s+|this\s+|current\s+|active\s+|that\s+)?(?:app|application|program|window)$", "close app"),
            (@"^(?:close it|close this|close that|quit|quit app|exit app)$", "close app"),
            (@"^(?:zapri|zaprite|ugasni)\s+(.+)$", "close app named $1"),

            // ---------- links & search results
            (@"^(?:click|open|press|tap|select|go to)\s+(?:on\s+)?(?:the\s+)?" + Num + @"\s+(?:search\s+)?(?:result|hit)$", "open result $1"),
            (@"^(?:click|open|press|tap|select|go to)\s+(?:on\s+)?(?:the\s+)?(?:search\s+)?(?:result|hit)\s+(?:number\s+)?" + Num + "$", "open result $1"),
            (@"^(?:click|open|press|tap|select|follow)\s+(?:on\s+)?(?:the\s+)?" + Num + @"\s+link$", "click link $1"),
            (@"^(?:click|open|press|tap|select|follow)\s+(?:on\s+)?(?:the\s+)?link\s+(?:number\s+)?" + Num + "$", "click link $1"),
            (@"^(?:click|open|press|tap|follow)\s+(?:on\s+)?(?:the\s+)?link\s+(?:to\s+|called\s+|named\s+|that says\s+)?(.+)$", "click link $1"),
            (@"^(?:klikni|odpri|izberi|pojdi na)\s+(?:na\s+)?" + Num + @"\s+(?:rezultat|zadetek)$", "open result $1"),
            (@"^(?:klikni|odpri|izberi|pojdi na)\s+(?:na\s+)?(?:rezultat|zadetek)\s+(?:številka\s+|stevilka\s+)?" + Num + "$", "open result $1"),
            (@"^(?:klikni|odpri|izberi)\s+(?:na\s+)?" + Num + @"\s+(?:povezavo|povezava|link)$", "click link $1"),
            (@"^(?:klikni|odpri|izberi)\s+(?:na\s+)?(?:povezavo|povezava|link)\s+(?:številka\s+|stevilka\s+)?" + Num + "$", "click link $1"),
            (@"^(?:klikni|odpri)\s+(?:na\s+)?(?:povezavo|link)\s+(.+)$", "click link $1"),

            // ---------- camera & screenshots
            (@"^(?:take|snap|capture|make|shoot)\s+(?:a\s+|me\s+a\s+|one\s+)?(?:photo|picture|pic|selfie|photograph)(?:\s+of me)?(?:\s+with (?:the\s+)?camera)?$", "take photo"),
            (@"^(?:fotografiraj|slikaj|poslikaj)(?:\s+me)?$", "take photo"),
            (@"^(?:naredi|posnemi|zajemi|vzemi)\s+(?:eno\s+)?(?:fotografijo|sliko|fotko|selfi|selfie)(?:\s+s kamero)?$", "take photo"),
            (@"^(?:take|make|capture)\s+(?:a\s+)?(?:screenshot|screen shot|screen capture)$|^(?:screenshot|screen shot)$", "take screenshot"),
            (@"^(?:naredi\s+|zajemi\s+)?(?:posnetek zaslona|zaslonsko sliko|zaslonski posnetek)$|^zajemi zaslon$", "take screenshot"),

            // ---------- scrolling & page navigation
            (@"^(?:pomakni|premakni|scrollaj|skrolaj|skrolej|drsi|listaj)\s+(?:se\s+)?(?:stran\s+)?(?:malo\s+)?(?:dol|navzdol)$|^(?:dol|navzdol)$", "scroll down"),
            (@"^(?:pomakni|premakni|scrollaj|skrolaj|skrolej|drsi|listaj)\s+(?:se\s+)?(?:stran\s+)?(?:malo\s+)?(?:gor|navzgor)$|^(?:gor|navzgor)$", "scroll up"),
            (@"^scroll\s+(?:the page\s+)?(?:a bit\s+|a little\s+|more\s+)?down(?:\s+a bit|\s+a little|\s+more)?$", "scroll down"),
            (@"^scroll\s+(?:the page\s+)?(?:a bit\s+|a little\s+|more\s+)?up(?:\s+a bit|\s+a little|\s+more)?$", "scroll up"),
            (@"^(?:page down|stran dol|naslednja stran)$", "page down"),
            (@"^(?:page up|stran gor)$", "page up"),
            (@"^(?:go to\s+)?(?:the\s+)?top(?: of the page)?$|^(?:pojdi\s+)?na vrh(?: strani)?$", "go top"),
            (@"^(?:go to\s+)?(?:the\s+)?bottom(?: of the page)?$|^(?:pojdi\s+)?na dno(?: strani)?$", "go bottom"),
            (@"^(?:nazaj|pojdi nazaj|vrni se|go back|back|previous page)$", "go back"),
            (@"^(?:naprej|pojdi naprej|go forward|forward|next page)$", "go forward"),
            (@"^(?:osveži|osvezi|osveži stran|osvezi stran|ponovno naloži|ponovno nalozi|reload|refresh|refresh page|reload page|refresh the page|reload the page|refresh this page)$", "refresh"),
            (@"^(?:naslovna vrstica|pojdi v naslovno vrstico|address bar)$", "address bar"),
            (@"^(?:približaj|priblizaj|zoom in)$", "zoom in"),
            (@"^(?:oddalji|zoom out)$", "zoom out"),

            // ---------- mouse buttons
            (@"^(?:klikni|levi klik|klik|kliknite)$", "click"),
            (@"^(?:dvoklik|dvojni klik|dvakrat klikni|klikni dvakrat|dvo klik)$", "double click"),
            (@"^(?:desni klik|klikni desno|desno klikni)$", "right click"),
            (@"^(?:klikni|kliknite|pritisni)\s+(?:na\s+)?(?:to|tukaj|tu|sem)$", "click this"),
            (@"^(?:odpri)\s+(?:to|tole|tukaj)$", "open this"),

            // ---------- keys
            (@"^(?:pritisni\s+)?(?:enter|potrdi|vnesi)$", "press enter"),
            (@"^(?:pritisni\s+)?(?:escape|esc|prekliči|preklici)$", "press escape"),
            (@"^(?:pritisni\s+)?(?:tab|tabulator)$", "press tab"),
            (@"^(?:pritisni\s+)?(?:presledek|preslednica|space|press space)$", "press space"),
            (@"^(?:briši|brisi|vračalka|vracalka)$", "backspace"),
            (@"^(?:nova vrstica|v novo vrstico|new line|next line|newline)$", "new line"),
            (@"^(?:nov odstavek|new paragraph)$", "new paragraph"),
            (@"^(?:izbriši|izbrisi|briši|brisi)\s+(?:zadnjo\s+)?besedo$|^(?:delete|remove)\s+(?:the\s+)?(?:last\s+)?word$", "delete word"),

            // ---------- windows
            (@"^(?:pomanjšaj|pomanjsaj|minimiziraj|skrij)\s+(?:to\s+)?(?:okno|aplikacijo)$|^(?:pomanjšaj|pomanjsaj|minimiziraj)$", "minimize"),
            (@"^(?:povečaj|povecaj|maksimiraj)\s+(?:to\s+)?(?:okno|aplikacijo)$|^(?:maksimiraj|čez cel zaslon|cez cel zaslon|celozaslonsko)$", "maximize"),
            (@"^(?:pokaži|pokazi)\s+namizje$|^namizje$|^(?:pomanjšaj|pomanjsaj)\s+vsa okna$", "show desktop"),
            (@"^(?:preklopi|zamenjaj)\s+okno$|^naslednje okno$", "switch window"),
            (@"^(?:pripni|daj|premakni)\s+(?:okno\s+)?(?:na\s+)?levo$", "snap left"),
            (@"^(?:pripni|daj|premakni)\s+(?:okno\s+)?(?:na\s+)?desno$", "snap right"),
            (@"^(?:preklopi na|pojdi na|pokaži|pokazi)\s+(.+)$", "focus $1"),

            // ---------- editing
            (@"^(?:kopiraj|kopiraj to)$", "copy"),
            (@"^(?:prilepi|prilepi to)$", "paste"),
            (@"^(?:izreži|izrezi)$", "cut"),
            (@"^(?:razveljavi|razveljavi to)$", "undo"),
            (@"^(?:uveljavi|ponovi|uveljavi ponovno)$", "redo"),
            (@"^(?:shrani|shrani datoteko|shrani dokument)$", "save"),
            (@"^(?:izberi vse|označi vse|oznaci vse)$", "select all"),
            (@"^(?:natisni|tiskaj|print)$", "print"),
            (@"^(?:krepko|odebeli|bold)$", "bold"),
            (@"^(?:ležeče|lezece|poševno|posevno|italic)$", "italic"),
            (@"^(?:podčrtaj|podcrtaj|underline)$", "underline"),
            (@"^(?:izbriši to|izbrisi to|briši zadnje|brisi zadnje|izbriši zadnje|izbrisi zadnje)$", "scratch that"),

            // ---------- media & system
            (@"^(?:glasneje|bolj glasno|povečaj glasnost|povecaj glasnost|zvok gor|turn (?:it|the volume) up)$", "volume up"),
            (@"^(?:tišje|tisje|bolj tiho|zmanjšaj glasnost|zmanjsaj glasnost|zvok dol|turn (?:it|the volume) down)$", "volume down"),
            (@"^(?:utišaj|utisaj|izklopi zvok|vklopi zvok|brez zvoka)$|^(?:utišaj|utisaj)\s+(?:zvok|računalnik|racunalnik|glasbo|vse)$", "mute"),
            (@"^(?:predvajaj|ustavi|pavza|nadaljuj|premor)$", "play pause"),
            (@"^(?:naslednja|naslednjo)\s+(?:pesem|skladbo|skladba)$", "next track"),
            (@"^(?:prejšnja|prejsnja|prejšnjo|prejsnjo)\s+(?:pesem|skladbo|skladba)$", "previous track"),
            (@"^(?:zakleni)\s+(?:računalnik|racunalnik|zaslon|pc)$", "lock computer"),
            (@"^(?:start meni|začetni meni|zacetni meni|odpri start)$", "start menu"),

            // ---------- prefix commands with a payload (keep last)
            (@"^(?:odpri|zaženi|zazeni|poženi|pozeni|vklopi)\s+(.+)$", "open $1"),
            (@"^(?:poišči|poisci|išči|isci|poguglaj|googlaj|guglaj)\s+(?:na\s+googlu\s+|na\s+internetu\s+|po\s+internetu\s+)?(.+)$", "search for $1"),
            (@"^(?:klikni|kliknite|pritisni)\s+(?:na\s+)?(?:gumb\s+)?(.+)$", "click $1"),
        };

        return r.Select(x => (new Regex(x.Item1, RegexOptions.Compiled | RegexOptions.CultureInvariant), x.Item2)).ToArray();
    }

    /// <summary>Fixed commands we know, used to repair mishearings ("close tap" → "close tab").</summary>
    private static readonly string[] KnownPhrases =
    {
        "close tab", "close all tabs", "close app", "new tab", "next tab", "previous tab", "reopen tab",
        "take photo", "take a photo", "take screenshot", "scroll down", "scroll up", "go back", "go forward",
        "refresh", "show numbers", "show grid", "hide", "click", "double click", "right click", "press enter",
        "press escape", "minimize", "maximize", "show desktop", "switch window", "snap left", "snap right",
        "copy", "paste", "cut", "undo", "redo", "save", "select all", "volume up", "volume down", "mute",
        "new line", "new paragraph", "delete word", "nova vrstica", "nov odstavek", "izbriši besedo", "utišaj zvok",
        "click first link", "open first result", "move mouse up", "move mouse down", "move mouse left", "move mouse right",
        "zapri zavihek", "zapri vse zavihke", "zapri aplikacijo", "zapri program", "zapri okno", "nov zavihek",
        "naslednji zavihek", "prejšnji zavihek", "fotografiraj", "slikaj", "naredi fotografijo", "posnetek zaslona",
        "pomakni dol", "pomakni gor", "pojdi nazaj", "osveži stran", "pokaži številke", "pokaži mrežo",
        "odpri beležnico", "odpri kalkulator", "naredi posnetek zaslona", "poišči recepte", "koliko je ura",
        "klikni prvo povezavo", "odpri prvi rezultat", "desni klik", "dvojni klik", "pritisni enter",
        "pomanjšaj okno", "povečaj okno", "pokaži namizje", "preklopi okno", "kopiraj", "prilepi", "razveljavi",
        "shrani", "izberi vse", "glasneje", "tišje", "utišaj", "premakni miško gor", "premakni miško dol",
        "premakni miško levo", "premakni miško desno"
    };

    /// <summary>
    /// True when the text is a command as spoken, without any guessing: an exact rule match for a fixed command,
    /// or a payload command ("odpri …", "open …", "poišči …") whose verb was heard exactly.
    /// </summary>
    public static bool IsExactCommand(string norm)
    {
        if (string.IsNullOrWhiteSpace(norm)) return false;
        string s = FixSlips(StripPoliteness(norm));
        if (TryMouseCommand(s) != null) return true;
        string? ruled = ApplyRules(s, out bool payload);
        if (ruled == null) return false;
        if (!payload) return true;
        string first = s.Split(' ')[0];
        return CommandVerbs.Contains(first);
    }

    public static string Canonicalize(string norm, bool allowFuzzy = true, double fuzzyThreshold = 0.82)
    {
        if (string.IsNullOrWhiteSpace(norm)) return norm;
        string s = FixSlips(StripPoliteness(norm));

        string? mouse = TryMouseCommand(s);
        if (mouse != null) return mouse;

        string? ruled = ApplyRules(s, out bool ruledPayload);
        if (ruled != null && !(ruledPayload && allowFuzzy)) return ruled;

        if (allowFuzzy)
        {
            // Strict = a text field is focused: repairs may only produce fixed commands, never
            // "open …" / "search …" / "click …", so mumbled dictation can't launch things.
            bool strict = fuzzyThreshold >= 0.86;

            // A catch-all rule ("klikni <anything>" → "click …") matched garbled words. If a repaired reading is
            // a real fixed command ("kliknij na pervo povezava" → "click link 1"), prefer that.
            if (ruled != null)
            {
                string repairedFirst = RepairWords(s, s.Split(' ').Length, strict ? 0.86 : 0.74);
                if (repairedFirst != s && ApplyRules(repairedFirst, out bool p2) is string better && !p2) return better;
                // "Odpri nav zavihek" is not an app called "nav zavihek".
                return strict ? ruled : SoundsLikeFixedCommand(s) ?? ruled;
            }

            // Whisper glues words together when people talk fast: "Zaprzavihak", "Odprikrom", "Podispat".
            string unglued = SplitGluedVerb(s);
            if (unglued != s)
            {
                string again = Canonicalize(unglued, allowFuzzy, fuzzyThreshold);
                if (again != unglued && !(strict && IsPayloadCommand(again))) return again;
                if (!strict) s = unglued;
            }

            int words = s.Split(' ').Length;

            // 1. Whole phrase sounds like a known command ("zapri za vijek", "skrol daun", "fotografira je").
            if (words <= 5)
            {
                string? best = null;
                double bestScore = 0;
                foreach (var phrase in KnownPhrases)
                {
                    if (Math.Abs(phrase.Length - s.Length) > Math.Max(4, phrase.Length / 3)) continue;
                    double sc = Math.Max(SpeechText.Similarity(s, phrase), FuzzyPhrase.Similar(s, phrase) - 0.03);
                    if (sc > bestScore) { bestScore = sc; best = phrase; }
                }
                if (best != null && bestScore >= fuzzyThreshold)
                {
                    string? m2 = TryMouseCommand(best);
                    if (m2 != null) return m2;
                    return ApplyRules(best, out _) ?? NormalizeCanonicalAliases(best);
                }
            }

            // 2. Word-by-word repair of misheard command words, then the normal rules again
            //    ("odpr krom" → "odpri krom" → "open krom", "klinki na prvo povezav" → "click link 1").
            if (words <= 8)
            {
                string repaired = RepairWords(s, words, strict ? 0.86 : 0.74);
                if (repaired != s)
                {
                    string? m3 = TryMouseCommand(repaired);
                    if (m3 != null) return m3;
                    string? r2 = ApplyRules(repaired, out bool hasPayload);
                    if (r2 != null && !(strict && hasPayload)) return r2;
                    // English commands without a rule ("minimise" → "minimize") are matched later on the text itself.
                    if (r2 == null && (!strict || KnownPhrases.Contains(repaired))) return repaired;
                }
            }
        }

        return s;
    }

    /// <summary>A longer fixed command that sounds almost the same and starts with the same verb.</summary>
    private static string? SoundsLikeFixedCommand(string s)
    {
        string verb = s.Split(' ')[0];
        string? best = null;
        double bestScore = 0.84;
        foreach (var (text, _) in CommandRescorer.BuiltInPhrases)
        {
            string phrase = SpeechText.Normalize(text);
            if (phrase.Length < 10 || !phrase.Contains(' ') || phrase.Split(' ')[0] != verb) continue;
            double score = FuzzyPhrase.Similar(s, phrase);
            if (score > bestScore) { bestScore = score; best = phrase; }
        }
        return best != null && ApplyRules(best, out bool payload) is string fixedCommand && !payload ? fixedCommand : null;
    }

    private static readonly string[] CommandVerbs =
    {
        "odpri", "zapri", "klikni", "poišči", "premakni", "pomakni", "pokaži", "skrij", "pritisni", "preklopi", "osveži",
        "fotografiraj", "slikaj", "naredi", "pojdi", "izberi", "kopiraj", "prilepi", "shrani", "razveljavi", "pomanjšaj",
        "povečaj", "zaženi", "približaj", "oddalji", "utišaj", "glasneje", "tišje", "minimiziraj", "maksimiraj", "zakleni",
        "open", "close", "click", "search", "scroll", "press", "show", "hide", "switch", "refresh", "minimize", "maximize",
        "select", "copy", "paste", "save", "undo", "redo", "launch", "start", "take", "move", "zoom", "reload", "mute"
    };

    private static readonly string[] CommandNouns =
    {
        "zavihek", "zavihke", "aplikacijo", "program", "okno", "povezavo", "rezultat", "zadetek", "miško", "kazalec",
        "stran", "številke", "mrežo", "namizje", "fotografijo", "sliko", "posnetek", "zaslona", "glasnost", "dol", "gor",
        "levo", "desno", "nazaj", "naprej", "prvo", "drugo", "tretjo", "prvi", "drugi", "tretji",
        "tab", "tabs", "window", "link", "result", "mouse", "cursor", "photo", "picture", "screenshot", "numbers", "grid",
        "desktop", "page", "down", "back", "forward", "first", "second", "third"
    };

    private static readonly HashSet<string> CommandVocabulary =
        new(CommandVerbs.Concat(CommandNouns), StringComparer.Ordinal);

    private static bool IsPayloadCommand(string c) =>
        Regex.IsMatch(c, @"^(?:open|search for|click|close app named|focus)\s") && !Regex.IsMatch(c, @"^click link \d+$");

    private static readonly string[] GlueVerbs =
    {
        "odpri", "zapri", "klikni", "poišči", "premakni", "pomakni", "pokaži", "pojdi", "preklopi", "zaženi",
        "naredi", "izberi", "open", "close", "click", "scroll", "search"
    };

    /// <summary>"zaprzavihak" → "zapri zavihak", "odprikrom" → "odpri krom". Only the first word.</summary>
    private static string SplitGluedVerb(string s)
    {
        int sp = s.IndexOf(' ');
        string first = sp < 0 ? s : s[..sp];
        string tail = sp < 0 ? "" : s[sp..];
        if (first.Length < 7 || CommandVocabulary.Contains(first)) return s;

        string? bestSplit = null;
        double bestScore = 0;
        foreach (var v in GlueVerbs)
        {
            for (int len = v.Length - 1; len <= v.Length + 1; len++)
            {
                if (len < 3 || first.Length - len < 3) continue;
                double pre = FuzzyPhrase.Similar(first[..len], v);
                if (pre < 0.78) continue;
                string rest = first[len..];
                double score = pre;
                if (CommandVocabulary.Contains(rest)) score += 0.6;
                else if (FuzzyPhrase.BestWord(rest, CommandNouns, 0.74) != null) score += 0.4;
                if (score > bestScore) { bestScore = score; bestSplit = v + " " + rest; }
            }
        }
        return bestSplit == null ? s : bestSplit + tail;
    }

    /// <summary>Replaces misheard command words with the closest known one. The verb (first word) is always
    /// checked; other words only in short utterances, so free text after "search for" is left alone.</summary>
    private static string RepairWords(string s, int wordCount, double threshold)
    {
        var parts = s.Split(' ');
        bool changed = false;
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0 && wordCount > 4) break;
            string w = parts[i];
            if (w.Length < 3 || CommandVocabulary.Contains(w)) continue;
            var vocab = i == 0 ? CommandVerbs : CommandNouns;
            string? fix = FuzzyPhrase.BestWord(w, vocab, threshold);
            if (fix == null) continue;
            parts[i] = fix;
            changed = true;
        }

        // "za vijek" / "po vezavo": a command noun split in two.
        string joined = string.Join(' ', parts);
        for (int i = 1; i + 1 < parts.Length && wordCount <= 5; i++)
        {
            string fix = FuzzyPhrase.BestWord(parts[i] + parts[i + 1], CommandNouns, threshold) ?? "";
            if (fix.Length > 0 && !CommandVocabulary.Contains(parts[i]) && !CommandVocabulary.Contains(parts[i + 1]))
            {
                var list = parts.ToList();
                list[i] = fix;
                list.RemoveAt(i + 1);
                joined = string.Join(' ', list);
                changed = true;
                break;
            }
        }
        return changed ? joined : s;
    }

    private static string NormalizeCanonicalAliases(string s) => s switch
    {
        "take a photo" => "take photo",
        "click first link" => "click link 1",
        "open first result" => "open result 1",
        _ => s
    };

    private static string? ApplyRules(string s, out bool hasPayload)
    {
        hasPayload = false;
        foreach (var (re, replacement) in Rules)
        {
            var m = re.Match(s);
            if (!m.Success) continue;
            hasPayload = replacement.Contains("$1") && !Regex.IsMatch(replacement, @"^(?:close|click link|open result) \$1");
            string result = m.Result(replacement).Trim();
            // Convert any number word captured in $1 into digits ("close three tabs" → "close 3 tabs").
            result = Regex.Replace(result, @"\b(close|click link|open result)\s+(\S+)(\s+tabs)?$", mm =>
            {
                int? n = ParseNumber(mm.Groups[2].Value);
                return n.HasValue ? $"{mm.Groups[1].Value} {n.Value}{mm.Groups[3].Value}" : mm.Value;
            });
            return result;
        }
        return null;
    }

    /// <summary>
    /// Typical Whisper slips on short Slovenian commands (measured with whisper-base/small):
    /// "Zapri za vihak", "Kliknji na prvo", "Premaknim misko gorg", "Fotografira je".
    /// </summary>
    private static readonly (Regex re, string fix)[] SlipFixes =
    {
        (new Regex(@"\b(?:kliknji|kliknij|klikne|kliknite|klinki|kliki)\b", RegexOptions.Compiled), "klikni"),
        (new Regex(@"\b(?:zapre|zaprite|zapr|zaprij|zaprej)\b", RegexOptions.Compiled), "zapri"),
        (new Regex(@"\b(?:odpre|odprite|odprij|odprej|odpris)\b", RegexOptions.Compiled), "odpri"),
        // "Odpri nov zavihek" / "Odpri Word" run together or split by Whisper ("Odprinno zavihek", "Od privord").
        (new Regex(@"\bodpri[mn]n?o\b", RegexOptions.Compiled), "odpri nov"),
        (new Regex(@"^od\s+pri(?=\w{2,})", RegexOptions.Compiled), "odpri "),
        (new Regex(@"\b(?:pribeležnic\w*|pribeležnice|pribeleznice|beležnice|beleznice|beležnico|beleznico)\b", RegexOptions.Compiled), "beležnico"),
        // "Poišči …" heard as "Pojihšči", "Pojisti", "Pojšči".
        (new Regex(@"\b(?:po[jv]?ihš?či|po[jv]?ihsci|po[jv]i[šs]či|pojisci|pojistir?|pojšči|pojsci|poišći|poisci|povijšči)\b", RegexOptions.Compiled), "poišči"),
        (new Regex(@"\bje u ura\b", RegexOptions.Compiled), "je ura"),
        (new Regex(@"\b(?:naridi|naredy|naredii)\b", RegexOptions.Compiled), "naredi"),
        (new Regex(@"\b(?:postnitek|posnetk|posneteg)\b", RegexOptions.Compiled), "posnetek"),
        (new Regex(@"\bza\s+slona\b", RegexOptions.Compiled), "zaslona"),
        (new Regex(@"\b(?:pokażište|pokaziste|pokažište|pokazište)\b", RegexOptions.Compiled), "pokaži številke"),
        (new Regex(@"\b(?:viltke|številk[ei]|stevilk[ei]|vilke)\b", RegexOptions.Compiled), "številke"),
        (new Regex(@"\b(?:premaknim|premakne|premaknite|premakn)\b", RegexOptions.Compiled), "premakni"),
        (new Regex(@"\b(?:pomaknim|pomakne|pomaknite)\b", RegexOptions.Compiled), "pomakni"),
        (new Regex(@"\b(?:za vihek|za vihak|zavihak|zavihk|za vijek|zavijek)\b", RegexOptions.Compiled), "zavihek"),
        (new Regex(@"\b(?:za vihke|zavihk[ie])\b", RegexOptions.Compiled), "zavihke"),
        (new Regex(@"^(?:fotografira je|fotografira|fotografirej|fotografiri|photographier|fotografiar|photograph|fotografiraj ai)$", RegexOptions.Compiled), "fotografiraj"),
        (new Regex(@"\b(?:povezava|povezave|pove zavo|povezav|povezau|povezvo|pove zava)\b", RegexOptions.Compiled), "povezavo"),
        (new Regex(@"\b(?:aplikacio|aplikacija|aplikacije)\b", RegexOptions.Compiled), "aplikacijo"),
        // Ordinals as Whisper hears them in fast speech ("na pervo povezava").
        (new Regex(@"\b(?:pervo|parvo|prv|pərvo|prvu)\b", RegexOptions.Compiled), "prvo"),
        (new Regex(@"\b(?:pervi|parvi)\b", RegexOptions.Compiled), "prvi"),
        (new Regex(@"\b(?:drugu|drogo)\b", RegexOptions.Compiled), "drugo"),
        (new Regex(@"\b(?:tretio|tretju|trečjo|tretjo)\b", RegexOptions.Compiled), "tretjo"),
    };

    /// <summary>
    /// Commands that Whisper tears apart in a new way every time ("Od pribelejnice", "Po tribe ležnica", "Pokazžište
    /// vylke", "Odprinol zaviše"), recognised by their skeleton with the spaces taken out.
    /// </summary>
    private static readonly (Regex re, string fix)[] TornApart =
    {
        (new Regex(@"^(?:od|pod|po|o)[pt]{0,2}ri?e?b[ei]l[a-zčšž]*n(?:ic|jic)[a-z]*$", RegexOptions.Compiled), "odpri beležnico"),
        (new Regex(@"^poka[zžs]+[išsj]{0,4}(?:t[eyi])?v[iyj]+[a-zšž]*l[a-z]*$", RegexOptions.Compiled), "pokaži številke"),
        (new Regex(@"^(?:odpri|od|o)?od?pri[mn]?n[oa][a-zž]?z[aouv]*v?i[hšjk]?[a-z]{0,2}$", RegexOptions.Compiled), "odpri nov zavihek"),
    };

    /// <summary>Question words misheard at the start of a sentence ("Poliko je ura?"). Safe on any text.</summary>
    public static string FixQuestionSlips(string norm)
    {
        if (string.IsNullOrEmpty(norm)) return norm;
        return Regex.Replace(norm.Replace("je u ura", "je ura"), @"^(?:poliko|koljko|koliku|holiko|toliko je ura)\b", m =>
            m.Value == "toliko je ura" ? "koliko je ura" : "koliko");
    }

    private static string FixSlips(string s)
    {
        if (s.Length is >= 10 and <= 30 && s.Count(c => c == ' ') is >= 1 and <= 4)
        {
            string joined = s.Replace(" ", "");
            foreach (var (re, fix) in TornApart)
                if (re.IsMatch(joined)) return fix;
        }
        s = Regex.Replace(s, @"^(?:pokażište|pokaziste|pokažište|pokazište)\s+(?:viltke|vilke|številke|stevilke)$", "pokaži številke");
        s = Regex.Replace(s, @"^(?:odprj|odpri)\s+(?:belježnico|beljeznico|beležnico|beleznico)$", "odpri beležnico");
        s = Regex.Replace(s, @"^(?:naridi|naredi)\s+(?:posnetek|postnitek)\s+(?:za\s+slona|zaslona)$", "naredi posnetek zaslona");

        foreach (var (re, fix) in SlipFixes) s = re.Replace(s, fix);
        return s;
    }

    private static string StripPoliteness(string s)
    {
        s = Regex.Replace(s, @"^(?:please|could you|can you|would you|hey pilot|pilot|prosim|a lahko|lahko|pa|in|zdaj|sedaj|now|ok|okay|okej)\s+", "");
        s = Regex.Replace(s, @"^(?:please|could you|can you|prosim|lahko)\s+", "");
        s = Regex.Replace(s, @"\s+(?:please|prosim|for me|zame|hvala|thanks|thank you)$", "");
        return s.Trim();
    }

    /// <summary>
    /// Mouse movement in any word order: "move the mouse up", "mouse left 200", "premakni miško malo desno",
    /// "kazalec na sredino", "move cursor to the top left corner".
    /// </summary>
    private static string? TryMouseCommand(string s)
    {
        if (!Regex.IsMatch(s, @"\b(?:mouse|cursor|pointer|miško|misko|miška|miska|kazalec|kazalca|kurzor)\b")) return null;
        if (Regex.IsMatch(s, @"\b(?:click|klikni|klik)\b")) return null; // "click with the mouse" etc. handled elsewhere

        // Prefix matches on purpose: Whisper often mangles endings ("gorg", "desnoo", "levu").
        bool up = Regex.IsMatch(s, @"\b(?:up\b|upward|gor|navzgor|zgoraj|top\b|vrh)");
        bool down = Regex.IsMatch(s, @"\b(?:down|dol|navzdol|spodaj|bottom|dno\b)");
        bool left = Regex.IsMatch(s, @"\b(?:left|lev)");
        bool right = Regex.IsMatch(s, @"\b(?:right|desn)");
        bool center = Regex.IsMatch(s, @"\b(?:center|centre|middle|sredino|sredina|sredini|center zaslona)\b");
        bool corner = Regex.IsMatch(s, @"\b(?:corner|kot|kotu|zgoraj|spodaj|top|bottom)\b");

        if (center) return "move mouse to center";
        if (corner && (up || down))
        {
            string pos = (up ? "top" : "bottom") + (left ? " left" : right ? " right" : "");
            return $"move mouse to {pos}";
        }

        string? dir = up ? "up" : down ? "down" : left ? "left" : right ? "right" : null;
        if (dir == null) return null;

        int amount = 150;
        var num = Regex.Match(s, @"\b(\d{1,4})\b");
        if (num.Success) amount = int.Parse(num.Groups[1].Value);
        else if (Regex.IsMatch(s, @"\b(?:bit|little|slightly|malo|malce|rahlo|čisto malo)\b")) amount = 50;
        else if (Regex.IsMatch(s, @"\b(?:lot|far|much|veliko|daleč|dalec|močno)\b")) amount = 450;

        return $"move mouse {dir} {amount}";
    }

    public static int? ParseNumber(string word)
    {
        if (int.TryParse(word, out int n)) return n;
        return word switch
        {
            "one" or "first" or "en" or "ena" or "eno" or "enega" or "prvi" or "prva" or "prvo" or "prvega" => 1,
            "two" or "second" or "dva" or "dve" or "dveh" or "drugi" or "druga" or "drugo" or "drugega" => 2,
            "three" or "third" or "tri" or "treh" or "tretji" or "tretja" or "tretjo" or "tretjega" => 3,
            "four" or "fourth" or "štiri" or "stiri" or "četrti" or "cetrti" or "četrta" or "četrto" or "cetrto" => 4,
            "five" or "fifth" or "pet" or "peti" or "peta" or "peto" => 5,
            "six" or "sixth" or "šest" or "sest" or "šesti" or "šesta" or "šesto" => 6,
            "seven" or "seventh" or "sedem" or "sedmi" or "sedma" or "sedmo" => 7,
            "eight" or "eighth" or "osem" or "osmi" or "osma" or "osmo" => 8,
            "nine" or "ninth" or "devet" or "deveti" or "deveta" or "deveto" => 9,
            "ten" or "tenth" or "deset" or "deseti" or "deseta" or "deseto" => 10,
            _ => null
        };
    }
}
