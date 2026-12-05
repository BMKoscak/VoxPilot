using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace VoxPilot.Services;

/// <summary>
/// Translates every static English string of the VoxPilot windows (Studio, top bar tooltips, tray menu,
/// banners). Untranslated strings fall back to English.
///
/// <see cref="ApplyToTree"/> walks a window's logical + visual tree and swaps TextBlock texts, string
/// Content and string ToolTips. The original English text is remembered per element, so switching
/// language back and forth always translates from the English source.
/// </summary>
public static class UiText
{
    private static readonly Dictionary<string, Dictionary<string, string>> Packs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sl"] = new(StringComparer.Ordinal)
        {
            // ---- Studio chrome & navigation
            ["Human Voice & Glass Edition"] = "Izdaja s človeškim glasom",
            ["◐ Theme: Match Windows"] = "◐ Tema: kot Windows",
            ["◐ Theme: Obsidian Glass"] = "◐ Tema: temno steklo",
            ["◐ Theme: Frosted Light"] = "◐ Tema: svetla",
            ["Blend automatically with your Windows Light/Dark mode & Accent Color"] = "Samodejno se prilagodi svetlemu/temnemu načinu in barvi poudarka v sistemu Windows",
            ["System-Wide Shortcuts"] = "Sistemske bližnjice",
            ["Ctrl+Shift+Space • Wake / Standby"] = "Ctrl+Shift+Preslednica • Zbudi / pripravljenost",
            ["Alt+Shift+Space • Dictate Toggle"] = "Alt+Shift+Preslednica • Vklop/izklop nareka",
            ["Ctrl+Shift+G • Show UI Numbers"] = "Ctrl+Shift+G • Pokaži številke",
            ["✦  Apps & Voice Nicknames"] = "✦  Aplikacije in vzdevki",
            ["🎙  Human Talkback Voices"] = "🎙  Človeški glasovi",
            ["⚡  Smart Context & Standby"] = "⚡  Pametni kontekst in pripravljenost",
            ["🧠  Local AI & System Blend"] = "🧠  Lokalna UI in sistem",

            // ---- Apps tab
            ["Auto-Recognized Installed Apps & Voice Nicknames"] = "Samodejno prepoznane aplikacije in glasovni vzdevki",
            ["Give any app an effortless custom voice name (comma-separated, any language)—e.g. set 'code' on Visual Studio Code so saying 'Open code' launches it immediately."] =
                "Vsaki aplikaciji lahko dodate svoje glasovno ime (ločeno z vejicami, v katerem koli jeziku) — npr. 'koda' za Visual Studio Code, da ga 'Odpri kodo' takoj zažene.",
            ["↻ Rescan Installed Apps"] = "↻ Ponovno poišči aplikacije",
            ["Custom voice nickname(s), e.g. code, studio, browser"] = "Glasovni vzdevki, npr. koda, studio, brskalnik",
            ["Save Alias"] = "Shrani vzdevek",
            ["Launch"] = "Zaženi",
            ["apps recognized"] = "prepoznanih aplikacij",
            ["Scanning..."] = "Iščem ...",
            ["Saved alias for"] = "Shranjen vzdevek za",

            // ---- Voices tab
            ["Human Voices"] = "Človeški glasovi",
            ["24 kHz Kokoro-82M Neural Studio"] = "24 kHz nevronski studio Kokoro-82M",
            ["+ Custom"] = "+ Po meri",
            ["Lifelike Human Talkback Studio"] = "Studio za naraven govorni odziv",
            ["Powered locally by Kokoro-82M neural speech—natural breath, warmth, and human intonation without robotic TTS artifacts."] =
                "Lokalno poganja nevronski govor Kokoro-82M — naraven dih, toplina in človeška intonacija brez robotskega zvoka.",
            ["Speak back naturally on commands & wake/standby"] = "Glasovno potrdi ukaze ter zbujanje/pripravljenost",
            ["Voice Persona Name"] = "Ime glasu",
            ["Base Real-Human Speaker"] = "Osnovni govorec",
            ["Natural Speaking Pace"] = "Hitrost govora",
            ["Voice Volume"] = "Glasnost glasu",
            ["Studio Warmth (Low EQ)"] = "Toplina (nizki toni)",
            ["Fine Pitch Tune"] = "Fina višina tona",
            ["Natural Speaking Pace: 1.03x"] = "Hitrost govora: 1.03x",
            ["Voice Volume: 95%"] = "Glasnost glasu: 95%",
            ["Studio Warmth (Low EQ): 0.0 dB"] = "Toplina (nizki toni): 0.0 dB",
            ["Fine Pitch Tune: 0.0 st (0 = Pure Human)"] = "Fina višina tona: 0.0 st (0 = naraven glas)",
            ["Optional Spoken Greeting Prefix (e.g. 'Sure thing.')"] = "Neobvezen uvodni pozdrav (npr. 'Seveda.')",
            ["Or Use Your Own Recorded Real Voice Clip"] = "Ali uporabite svoj posneti glas",
            ["● Record 3s Mic Clip"] = "● Posnemi 3 s z mikrofonom",
            ["Recording 3s..."] = "Snemam 3 s ...",
            ["Play recorded clip for confirmations"] = "Za potrditve predvajaj posnetek",
            ["▶ Audition Human Voice"] = "▶ Preizkusi glas",
            ["Speaking..."] = "Govorim ...",
            ["Hey! I'm right here at the top of your screen whenever you want to open an app or dictate."] =
                "Živjo! Tukaj na vrhu zaslona sem, kadar želite odpreti aplikacijo ali narekovati.",
            ["Activate This Voice"] = "Uporabi ta glas",
            ["Delete Custom Voice"] = "Izbriši glas",

            // ---- Context tab
            ["Smart Context & Standby Lifecycle"] = "Pametni kontekst in pripravljenost",
            ["VoxPilot inspects Windows UIAutomation focus automatically: it types naturally when an input is focused and executes OS actions otherwise."] =
                "VoxPilot samodejno preveri, kje je kazalec: če je izbrano polje za vnos, tipka besedilo, sicer izvaja ukaze.",
            ["Auto-capitalize sentences & smart punctuation"] = "Velika začetnica in pametna ločila",
            ["Wake Phrases from Standby (comma-separated)"] = "Fraze za zbujanje (ločene z vejicami)",
            ["Standby / Sleep Phrases (comma-separated)"] = "Fraze za pripravljenost (ločene z vejicami)",
            ["Save Wake & Standby Phrases"] = "Shrani fraze",
            ["Live Voice Simulator"] = "Preizkus ukazov",
            ["Run"] = "Zaženi",
            ["Try: 'open calculator', 'standby', 'hey pilot open notepad', 'show numbers'"] =
                "Poskusite: 'odpri kalkulator', 'zapri zavihek', 'klikni prvo povezavo', 'pokaži številke'",
            ["Custom Multilingual Voice Macros"] = "Lastni glasovni makri",
            ["When I say:"] = "Ko rečem:",
            ["Spoken Human Confirmation:"] = "Glasovna potrditev:",
            ["+ Add Macro"] = "+ Dodaj makro",
            ["Delete"] = "Izbriši",

            // ---- Models tab
            ["Audio Input & Local AI Engine"] = "Mikrofon in lokalni AI model",
            ["Choose your physical microphone input device, recognition model, and active UI/voice language."] =
                "Izberite mikrofon, model za razpoznavo govora in jezik vmesnika/glasu.",
            ["Microphone Input Device"] = "Mikrofon",
            ["Select Local Recognition Model"] = "Model za razpoznavo govora",
            ["Whisper Tiny INT8 (~41 MB • Cached • Best for Low-End PCs)"] = "Whisper Tiny INT8 (~41 MB • najhitrejši, najmanj natančen)",
            ["Whisper Base INT8 (~77 MB • Recommended • ~2 s per command)"] = "Whisper Base INT8 (~77 MB • priporočeno • ~2 s na ukaz)",
            ["Whisper Small INT8 (~245 MB • More accurate, 4× slower on laptops)"] = "Whisper Small INT8 (~245 MB • natančnejši, na prenosnikih 4× počasnejši)",
            ["Windows Offline SAPI (0 MB Download • Ultra-Light)"] = "Windows SAPI brez povezave (0 MB • zelo lahek)",
            ["Active Language (Morphs UI & Human Talkback Voice!)"] = "Jezik govora, vmesnika in glasu",
            ["Auto-Detect Language (99 Languages)"] = "Samodejno zaznaj jezik",
            ["Auto-detect chooses between (comma-separated codes, e.g. sl, en)"] = "Samodejna zaznava izbira med (kode, ločene z vejicami, npr. sl, en)",
            ["Translate foreign speech directly into English commands"] = "Tuj govor prevedi v angleške ukaze",
            ["Apply & Load Selected Model"] = "Uporabi in naloži model",
            ["Windows UI Blending & Low-End PC Tuning"] = "Videz in zmogljivost",
            ["Eco / Low-End PC Mode (2 CPU threads, low-power idle)"] = "Varčni način (manj CPU niti, počasnejša razpoznava)",
            ["Eco / Low-End PC Mode (fewer CPU threads, slower recognition)"] = "Varčni način (manj CPU niti, počasnejša razpoznava)",
            ["Dock Top Bar (Maximized windows snap cleanly underneath)"] = "Pripni vrstico na vrh (okna se umaknejo pod njo)",
            ["Microphone Speech Sensitivity Gate"] = "Občutljivost mikrofona",
            ["End-of-Speech Pause Cutoff"] = "Premor za konec stavka",
            ["Live System & Accent Synchronization"] = "Stanje sistema",
            ["Inspecting memory..."] = "Preverjam pomnilnik ...",
            ["Loading"] = "Nalagam",
            ["on local CPU..."] = "na lokalnem procesorju ...",
            ["Switched input device to"] = "Mikrofon zamenjan na",

            // ---- Top bar tooltips & labels
            ["Left-click: Toggle Listening / Standby (Ctrl+Shift+Space) • Right-click: Turn Mic Off"] =
                "Levi klik: poslušanje / pripravljenost (Ctrl+Shift+Preslednica) • Desni klik: izklopi mikrofon",
            ["Smart Context Inspector • Click to cycle Auto / Dictation-Only / Command-Only"] =
                "Pametni kontekst • Klik preklaplja Samodejno / Samo narek / Samo ukazi",
            ["Show clickable UI numbers on active window (Ctrl+Shift+G)"] = "Pokaži številke na gumbih in povezavah (Ctrl+Shift+G)",
            ["Show 9-zone mouse grid"] = "Pokaži mrežo z 9 polji",
            ["Installed Apps & Custom Voice Nicknames"] = "Aplikacije in glasovni vzdevki",
            ["Active UI & Voice Language (Auto-morphs when speaking in Auto-Detect mode!)"] = "Jezik vmesnika in glasu",
            ["Left-click: Human Talkback Voices • Right-click: Mute/Unmute"] = "Levi klik: glasovi • Desni klik: utišaj/vklopi",
            ["Toggle Full-Width Docked Bar vs Floating Dynamic Island Pill"] = "Preklopi med pripeto vrstico in plavajočim otokom",
            ["Open VoxPilot Glass Studio"] = "Odpri VoxPilot Studio",
            ["Minimize to System Tray"] = "Pomanjšaj v sistemsko vrstico",
            ["VoxPilot is controlling Windows..."] = "VoxPilot upravlja Windows ...",

            // ---- Tray menu & banners
            ["Show Top Voice Bar"] = "Pokaži glasovno vrstico",
            ["Open Glass Studio"] = "Odpri Studio",
            ["Listening Mode"] = "Poslušanje",
            ["Standby Mode"] = "Pripravljenost",
            ["Microphone Off"] = "Izklopi mikrofon",
            ["Exit VoxPilot"] = "Zapri VoxPilot",
            ["VoxPilot Active in Tray"] = "VoxPilot deluje v sistemski vrstici",
            ["Press Ctrl+Shift+Space or double-click the VoxPilot icon to show the bar."] = "Pritisnite Ctrl+Shift+Preslednica ali dvokliknite ikono VoxPilot.",
            ["Microphone off • Click Listening pill or press Ctrl+Shift+Space to wake"] = "Mikrofon izklopljen • kliknite gumb ali pritisnite Ctrl+Shift+Preslednica",
            ["Awake & listening • Focus any text field to auto-type, or speak a command"] = "Poslušam • kliknite v polje za narek ali izgovorite ukaz",
            ["Indexing installed Windows apps & warming local Whisper + Kokoro human voice..."] = "Iščem nameščene aplikacije in pripravljam razpoznavo govora ...",
            ["Ready"] = "Pripravljen",
            ["apps indexed"] = "aplikacij",
            ["Focus any input to auto-type, or say \"Open ...\""] = "kliknite v polje za narek ali recite \"Odpri ...\"",
            ["Recognition notice"] = "Napaka razpoznave",
            ["Local AI"] = "Lokalna UI",
            ["Smart Auto Context enabled"] = "Pametni samodejni način",
            ["Dictation-Only Mode"] = "Način samo narek",
            ["Command-Only Mode"] = "Način samo ukazi",
            ["Heard"] = "Slišal",
            ["Didn't catch a command"] = "Ukaza nisem prepoznal",
            ["Dictation mode."] = "Način nareka.",
            ["Command mode."] = "Način ukazov.",
            ["Smart mode."] = "Pametni način."
        }
    };

    public static string T(string english, string? lang)
    {
        if (string.IsNullOrEmpty(english) || string.IsNullOrWhiteSpace(lang)) return english;
        string code = lang.Split('-')[0].ToLowerInvariant();
        if (code == "en" || code == "auto") return english;
        return Packs.TryGetValue(code, out var pack) && pack.TryGetValue(english, out var tr) ? tr : english;
    }

    // ---------------- Tree translation ----------------

    /// <summary>
    /// Per-element source text + the value we last wrote. If code later changes the value itself
    /// (dynamic labels), the new value becomes the source instead of being overwritten with stale text.
    /// </summary>
    private sealed class Originals
    {
        public string? Text, TextApplied;
        public string? Content, ContentApplied;
        public string? ToolTip, ToolTipApplied;
    }

    private static string? Track(ref string? source, ref string? applied, string current, string? lang)
    {
        if (source == null || current != applied) source = current;
        applied = T(source, lang);
        return applied;
    }

    private static readonly ConditionalWeakTable<DependencyObject, Originals> Source = new();

    public static void ApplyToTree(DependencyObject? root, string? lang)
    {
        if (root == null) return;
        var visited = new HashSet<DependencyObject>();
        Walk(root, lang, visited);
    }

    private static void Walk(DependencyObject node, string? lang, HashSet<DependencyObject> visited)
    {
        if (!visited.Add(node)) return;
        TranslateNode(node, lang);

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject d) Walk(d, lang, visited);
        }

        if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)
        {
            int count = 0;
            try { count = VisualTreeHelper.GetChildrenCount(node); } catch { }
            for (int i = 0; i < count; i++)
            {
                Walk(VisualTreeHelper.GetChild(node, i), lang, visited);
            }
        }
    }

    private static void TranslateNode(DependencyObject node, string? lang)
    {
        var orig = Source.GetValue(node, _ => new Originals());

        if (node is TextBlock tb && tb.TemplatedParent == null &&
            !BindingOperations.IsDataBound(tb, TextBlock.TextProperty) && !string.IsNullOrWhiteSpace(tb.Text))
        {
            string? next = Track(ref orig.Text, ref orig.TextApplied, tb.Text, lang);
            if (next != null && next != tb.Text) tb.Text = next;
        }

        if (node is ContentControl cc && cc.Content is string s &&
            !BindingOperations.IsDataBound(cc, ContentControl.ContentProperty))
        {
            string? next = Track(ref orig.Content, ref orig.ContentApplied, s, lang);
            if (next != null && next != s) cc.Content = next;
        }

        if (node is FrameworkElement fe && fe.ToolTip is string tip &&
            !BindingOperations.IsDataBound(fe, FrameworkElement.ToolTipProperty))
        {
            string? next = Track(ref orig.ToolTip, ref orig.ToolTipApplied, tip, lang);
            if (next != null && next != tip) fe.ToolTip = next;
        }
    }
}
