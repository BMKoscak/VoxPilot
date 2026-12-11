using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VoxPilot.Models;

namespace VoxPilot.Services;

public enum OverlayRequest
{
    None,
    ShowNumbers,
    ShowGrid,
    HideAll
}

public class BrainDecision
{
    public bool Handled { get; set; }
    public string ActionCategory { get; set; } = "None";
    public string StatusFeedback { get; set; } = "";
    public string TalkbackText { get; set; } = "";
    public string AgentGlowLabel { get; set; } = "";
    public ListeningState? NewListeningState { get; set; }
    public ContextMode? NewContextMode { get; set; }
    public OverlayRequest OverlayChange { get; set; } = OverlayRequest.None;
    public bool ConfigUpdated { get; set; }
    /// <summary>Language of TalkbackText when it differs from the UI language (assistant answers follow the question).</summary>
    public string? TalkbackLanguage { get; set; }
    /// <summary>Further steps of a chained command ("open Chrome and then search for cats"), run in order after this one.</summary>
    public List<string>? FollowUpUtterances { get; set; }
    /// <summary>Pause before the next follow-up step (apps need time to open).</summary>
    public int FollowUpDelayMs { get; set; } = 450;
}

/// <summary>
/// Universal Context-Aware Windows Voice Agent:
///  - Localized natural human talkback replies in the active / auto-detected language
///  - Emits Claude Computer-Use style AgentGlowLabel ("VoxPilot is using ...") on every computer action
///  - Handles universal workflows: Google Docs/Sheets/Slides, Email composition, New Map/Folder, New File/Document,
///    Contextual pointer ("Open this", "Click that"), UIAutomation click-by-name, multi-step chained commands,
///    Smart Auto-Type vs OS Control, and Standby/Wake lifecycle.
/// </summary>
public class SmartVoiceBrain
{
    private readonly NativeOsController _os;

    public bool IsNumbersOverlayVisible { get; set; }
    public bool IsGridOverlayVisible { get; set; }

    /// <summary>Phone-assistant skills: time, timers, alarms, reminders, weather, maths, conversions, small talk.</summary>
    public AssistantSkills Skills { get; }

    public SmartVoiceBrain(NativeOsController os, string dataDir)
    {
        _os = os;
        Skills = new AssistantSkills(dataDir);
    }

    public BrainDecision ProcessUtterance(string rawTranscript, ListeningState currentState, AppConfig config, FocusContextInfo focus)
    {
        string trimmed = (rawTranscript ?? "").Trim();
        string norm = CommandCanonicalizer.FixQuestionSlips(NativeOsController.NormalizeText(trimmed));
        if (norm.StartsWith("koliko") && Regex.IsMatch(trimmed, @"^\W*(?:poliko|koljko|koliku|holiko|toliko je ura)\b", RegexOptions.IgnoreCase))
            trimmed = Regex.Replace(trimmed, @"^(\W*)(?:poliko|koljko|koliku|holiko|toliko(?= je ura))", "$1Koliko", RegexOptions.IgnoreCase);
        var loc = UiLocalizationService.Get(config.EffectiveUiLanguage);

        if (string.IsNullOrWhiteSpace(norm))
        {
            return new BrainDecision { Handled = false };
        }

        // ==========================================================
        // 1. STANDBY MODE GATE
        // ==========================================================
        var tokens = SpokenTokens(trimmed);

        if (currentState == ListeningState.Standby)
        {
            // Wake phrase anywhere near the start, however Whisper spelled or spaced it:
            // "Zbudi se.", "Zbudise", "Ej, zbudi se!", "Budi se", "zbudi se in odpri Chrome".
            var wake = MatchWakePhrase(tokens, config, maxLeadWords: 3);
            if (wake.end >= 0)
            {
                string remainder = StripLeadingFillers(string.Join(" ", tokens.Skip(wake.end).Select(t => t.raw)));
                if (string.IsNullOrWhiteSpace(NativeOsController.NormalizeText(remainder)))
                {
                    return new BrainDecision
                    {
                        Handled = true,
                        ActionCategory = "Wake",
                        NewListeningState = ListeningState.Listening,
                        StatusFeedback = loc.Listening,
                        TalkbackText = loc.ReplyAwake,
                        AgentGlowLabel = "VoxPilot is awake and listening"
                    };
                }

                var followUp = ProcessUtterance(remainder, ListeningState.Listening, config, focus);
                followUp.NewListeningState = ListeningState.Listening;
                return followUp;
            }

            return new BrainDecision
            {
                Handled = false,
                ActionCategory = "StandbyIgnored",
                StatusFeedback = $"{loc.Standby} (\"{Truncate(trimmed, 26)}\")"
            };
        }

        // A wake phrase said while already listening must not be typed into the focused field or run as
        // a command ("zbudi se" → alarm skill); just confirm.
        {
            var wakeAgain = MatchWakePhrase(tokens, config, maxLeadWords: 1);
            if (wakeAgain.end >= 0 && string.IsNullOrWhiteSpace(NativeOsController.NormalizeText(
                    StripLeadingFillers(string.Join(" ", tokens.Skip(wakeAgain.end).Select(t => t.raw))))))
            {
                return new BrainDecision
                {
                    Handled = true,
                    ActionCategory = "Wake",
                    StatusFeedback = loc.Listening
                };
            }
        }

        // ==========================================================
        // 2. GO TO STANDBY / SLEEP ("pojdi spat", "pojdi spat prosim", "standby" misheard as "stand by")
        // ==========================================================
        foreach (var sleep in config.StandbyPhrases)
        {
            if (string.IsNullOrWhiteSpace(sleep)) continue;
            int end = FuzzyPhrase.FindPhrase(tokens.Select(t => t.norm).ToList(), sleep, PhraseThreshold(sleep) + 0.04, maxLeadWords: 1);
            if (end >= 0 && string.IsNullOrWhiteSpace(NativeOsController.NormalizeText(
                    StripLeadingFillers(string.Join(" ", tokens.Skip(end).Select(t => t.raw))))))
            {
                return new BrainDecision
                {
                    Handled = true,
                    ActionCategory = "Standby",
                    NewListeningState = ListeningState.Standby,
                    OverlayChange = OverlayRequest.HideAll,
                    StatusFeedback = loc.StandbyBanner,
                    TalkbackText = loc.ReplyStandby
                };
            }
        }

        // ==========================================================
        // 2b. UNDERSTAND THE PHRASING: Slovenian / English variants / small mishearings → one canonical
        //     English command ("zapri ta zavihek" → "close tab"). Everything below matches on `cmd`.
        //     Stricter fuzzy repair while a text field is focused, so dictation isn't turned into commands.
        // ==========================================================
        string cmd = CommandCanonicalizer.Canonicalize(norm, allowFuzzy: true,
            fuzzyThreshold: focus.IsTextInputFocused ? 0.88 : 0.8);

        // ==========================================================
        // 3. MULTI-STEP CHAINED AGENT WORKFLOWS ("Open Notepad and write ...")
        // ==========================================================
        var chainedAppWrite = Regex.Match(
            trimmed,
            @"^(?:open|launch|start|odpri|otvori|öffne|abrir|ouvrir)\s+(.+?)\s+(?:and|in|ter|und|y|et)\s+(?:write|type|say|napiši|upisi|schreibe|escribe|écris)\s+(.+)$",
            RegexOptions.IgnoreCase);
        if (chainedAppWrite.Success)
        {
            string appPart = chainedAppWrite.Groups[1].Value.Trim();
            string textPart = chainedAppWrite.Groups[2].Value.Trim();
            var step1 = ProcessUtterance($"open {appPart}", ListeningState.Listening, config, focus);
            Task.Run(async () =>
            {
                await Task.Delay(1150);
                _os.TypeUnicodeString(FormatDictatedText(textPart, config.AutoCapitalizeDictation) + " ", false);
            });
            step1.StatusFeedback = $"{step1.StatusFeedback} + typing \"{Truncate(textPart, 26)}\"";
            step1.AgentGlowLabel = $"VoxPilot is opening {appPart} & writing your text...";
            return step1;
        }

        // 3b. GENERAL CHAINS: "open Chrome and then search for cats", "zapri zavihek in odpri YouTube",
        //     "odpri beležnico, potem napiši zdravo". Each part runs as its own command, in order.
        if (config.ContextMode != ContextMode.DictationOnly)
        {
            var parts = SplitChain(trimmed, strongOnly: config.ContextMode == ContextMode.Auto && focus.IsTextInputFocused);
            if (parts != null)
            {
                var first = ProcessUtterance(parts[0], ListeningState.Listening, config, focus);
                first.FollowUpUtterances = parts.Skip(1).ToList();
                first.FollowUpDelayMs = OpensSomething(parts[0]) ? 1600 : 450;
                first.StatusFeedback = $"[1/{parts.Count}] {first.StatusFeedback}";
                return first;
            }
        }

        // ==========================================================
        // 4. MODE SWITCHING
        // ==========================================================
        string lang = config.EffectiveUiLanguage;
        if (Regex.IsMatch(cmd, @"^(smart mode|auto mode|smart context)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", NewContextMode = ContextMode.Auto,
                StatusFeedback = UiText.T("Smart Auto Context enabled", lang), TalkbackText = UiText.T("Smart mode.", lang)
            };
        }
        if (Regex.IsMatch(cmd, @"^(dictation mode|dictation only|force dictation|start dictation|modo dictado|diktiermodus)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", NewContextMode = ContextMode.DictationOnly,
                StatusFeedback = UiText.T("Dictation-Only Mode", lang), TalkbackText = UiText.T("Dictation mode.", lang)
            };
        }
        if (Regex.IsMatch(cmd, @"^(command mode|commands only|stop dictation|modo comando|befehlsmodus)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", NewContextMode = ContextMode.CommandOnly,
                StatusFeedback = UiText.T("Command-Only Mode", lang), TalkbackText = UiText.T("Command mode.", lang)
            };
        }

        // ==========================================================
        // 5. SCREEN OVERLAYS (UI Numbers & 9-Zone Mouse Grid)
        // ==========================================================
        if (Regex.IsMatch(cmd, @"^(show numbers|numbers|number overlay|display numbers|show links|nummern anzeigen|mostrar números)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.ShowNumbers,
                StatusFeedback = loc.ReplyNumbersUp, TalkbackText = loc.ReplyNumbersUp,
                AgentGlowLabel = "VoxPilot is inspecting clickable UI controls..."
            };
        }
        if (Regex.IsMatch(cmd, @"^(show grid|mouse grid|grid|open grid|raster anzeigen|mostrar cuadrícula)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.ShowGrid,
                StatusFeedback = loc.ReplyGridUp, TalkbackText = loc.ReplyGridUp,
                AgentGlowLabel = "VoxPilot is projecting the screen mouse grid..."
            };
        }
        if (Regex.IsMatch(cmd, @"^(hide numbers|hide grid|close overlay|cancel overlay|hide)$") &&
            (IsNumbersOverlayVisible || IsGridOverlayVisible))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.HideAll,
                StatusFeedback = "Hid screen overlay"
            };
        }

        int? spokenNumber = TryParseSpokenNumber(norm) ?? TryParseSpokenNumber(cmd);
        if (IsNumbersOverlayVisible && spokenNumber.HasValue)
        {
            bool ok = _os.ClickBadgeNumber(spokenNumber.Value, out string clickMsg);
            return new BrainDecision
            {
                Handled = ok, ActionCategory = "Command", OverlayChange = OverlayRequest.HideAll,
                StatusFeedback = clickMsg, TalkbackText = string.Format(loc.ReplyClicked, $"#{spokenNumber.Value}"),
                AgentGlowLabel = $"VoxPilot is clicking UI control #{spokenNumber.Value}..."
            };
        }
        if (IsGridOverlayVisible && spokenNumber.HasValue && spokenNumber.Value is >= 1 and <= 9)
        {
            string res = _os.ExecuteMouseZone(spokenNumber.Value, click: true);
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.HideAll,
                StatusFeedback = res, TalkbackText = string.Format(loc.ReplyClicked, $"{spokenNumber.Value}"),
                AgentGlowLabel = $"VoxPilot is clicking screen zone {spokenNumber.Value}..."
            };
        }

        // ==========================================================
        // 6. UNIVERSAL COMPUTER WORKFLOWS (Folders/Maps, Files/Docs, Google Docs, Email!)
        // ==========================================================
        var universal = TryExecuteUniversalAgentWorkflow(trimmed, cmd, loc);
        if (universal != null) return universal;

        // ==========================================================
        // 7. VOICE APP NICKNAMING
        // ==========================================================
        var renameMatch = Regex.Match(trimmed, @"^(?:rename|nickname|alias|poimenuj)\s+(.+?)\s+(?:to|as|kot|v)\s+(.+)$", RegexOptions.IgnoreCase);
        if (renameMatch.Success)
        {
            string origName = renameMatch.Groups[1].Value.Trim();
            string newAlias = NativeOsController.NormalizeText(renameMatch.Groups[2].Value);
            var app = _os.FindBestMatchingApp(origName);
            if (app != null && !string.IsNullOrWhiteSpace(newAlias))
            {
                app.CustomNicknames = string.IsNullOrWhiteSpace(app.CustomNicknames) ? newAlias : $"{app.CustomNicknames}, {newAlias}";
                config.AppNicknames[app.Key] = app.CustomNicknames;
                return new BrainDecision
                {
                    Handled = true, ConfigUpdated = true, ActionCategory = "Command",
                    StatusFeedback = $"Saved alias \"{newAlias}\" → {app.Name}",
                    TalkbackText = $"{app.Name} → {newAlias}.",
                    AgentGlowLabel = $"VoxPilot is saving voice nickname \"{newAlias}\"..."
                };
            }
        }

        // ==========================================================
        // 8. DICTATION EDITING & EXPLICIT "TYPE ..."
        // ==========================================================
        if (Regex.IsMatch(cmd, @"^(scratch that|delete last|undo dictation|erase that|delete that|lösche das|borrar eso)$"))
        {
            if (_os.ScratchLastDictation(out int erased))
            {
                return new BrainDecision
                {
                    Handled = true, ActionCategory = "Command",
                    StatusFeedback = $"Erased last phrase ({erased} chars)",
                    TalkbackText = loc.ReplyErased,
                    AgentGlowLabel = "VoxPilot is erasing last dictated text..."
                };
            }
            string u = _os.ExecuteShortcut("undo");
            return new BrainDecision { Handled = true, ActionCategory = "Command", StatusFeedback = u, TalkbackText = loc.ReplyErased };
        }

        var explicitType = Regex.Match(trimmed, @"^(?:type|write|dictate|input|escribe|schreibe|écris|napiši|napisi|natipkaj|vpiši|vpisi|upisi|напиши)\s+(.+)$", RegexOptions.IgnoreCase);
        if (explicitType.Success && !Regex.IsMatch(norm, @"^(?:write|napiši|napisi|escribe|schreibe|écris)\s+(?:an?\s+)?(?:email|e mail|mail|e pošto|mejl)"))
        {
            string body = FormatDictatedText(explicitType.Groups[1].Value.Trim(), config.AutoCapitalizeDictation);
            bool enter = Regex.IsMatch(body, @"\b(?:and press enter|press enter)$", RegexOptions.IgnoreCase);
            if (enter) body = Regex.Replace(body, @"\s*(?:and press enter|press enter)$", "", RegexOptions.IgnoreCase);
            _os.TypeUnicodeString(body + (enter ? "" : " "), enter);
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Dictation",
                StatusFeedback = $"Typed: \"{Truncate(body, 40)}\"",
                AgentGlowLabel = $"VoxPilot is typing into {focus.ProcessName}..."
            };
        }

        if (config.ContextMode == ContextMode.DictationOnly)
        {
            // Dictation-only used to type *everything*, so "close tab" / "zapri zavihek" ended up as text.
            // Clear multi-word commands still run; everything else is typed.
            if (cmd.Split(' ').Length >= 2)
            {
                var exactCmd = TryExecuteExplicitSystemCommand(trimmed, cmd, loc, exactOnly: true);
                if (exactCmd != null) return exactCmd;
            }
            return PerformAutoDictation(trimmed, norm, config, focus);
        }

        // ==========================================================
        // 9. CUSTOM USER MACROS
        // ==========================================================
        foreach (var macro in config.CustomMacros)
        {
            if (!macro.Enabled) continue;
            string mNorm = NativeOsController.NormalizeText(macro.Phrase);
            if (!string.IsNullOrEmpty(mNorm) && (norm == mNorm || NativeOsController.Similarity(norm, mNorm) >= 0.86))
            {
                string detail = RunMacro(macro);
                return new BrainDecision
                {
                    Handled = true, ActionCategory = "Command",
                    StatusFeedback = detail,
                    TalkbackText = string.IsNullOrWhiteSpace(macro.SpokenReply) ? detail : macro.SpokenReply,
                    AgentGlowLabel = $"VoxPilot is running macro \"{macro.Phrase}\"..."
                };
            }
        }

        // ==========================================================
        // 9b. PHONE-ASSISTANT SKILLS (time, timers, alarms, reminders, weather, maths, conversions, chat)
        //     Whole-sentence patterns only, so they never swallow PC commands or dictation.
        // ==========================================================
        var skill = Skills.TryHandle(trimmed, norm, config, textFieldFocused: focus.IsTextInputFocused);
        if (skill != null) return skill;

        // ==========================================================
        // 10. HIGH-CONFIDENCE SYSTEM COMMANDS
        // ==========================================================
        var sysDecision = TryExecuteExplicitSystemCommand(trimmed, cmd, loc);
        if (sysDecision != null) return sysDecision;

        // ==========================================================
        // 11. SMART CONTEXT AUTO-ROUTING
        // ==========================================================
        if (config.ContextMode == ContextMode.Auto && focus.IsTextInputFocused)
        {
            return PerformAutoDictation(trimmed, norm, config, focus);
        }

        var bareApp = norm.Split(' ').Length <= 3 ? _os.FindBestMatchingApp(norm) : null;
        if (bareApp != null)
        {
            string msg = _os.LaunchDiscoveredApp(bareApp);
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command",
                StatusFeedback = msg,
                TalkbackText = string.Format(loc.ReplyOpening, bareApp.Name),
                AgentGlowLabel = $"VoxPilot is launching {bareApp.Name}..."
            };
        }

        // Last resort: a short phrase that is the name of a button/link on screen ("Images", "Prijava").
        if (norm.Split(' ').Length <= 4 && _os.TryClickElementByName(trimmed, out string clickedUi))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command",
                StatusFeedback = clickedUi,
                TalkbackText = string.Format(loc.ReplyClicked, trimmed),
                AgentGlowLabel = $"VoxPilot is clicking \"{trimmed}\"..."
            };
        }

        return new BrainDecision
        {
            Handled = false,
            ActionCategory = "Unmatched",
            StatusFeedback = $"{UiText.T("Didn't catch a command", lang)}: \"{Truncate(trimmed, 38)}\""
        };
    }

    /// <summary>Words of the utterance, each with its original spelling and normalized form.</summary>
    private static List<(string raw, string norm)> SpokenTokens(string text)
    {
        var list = new List<(string, string)>();
        foreach (var raw in Regex.Split(text ?? "", @"\s+"))
        {
            string n = NativeOsController.NormalizeText(raw);
            if (n.Length > 0) list.Add((raw, n));
        }
        return list;
    }

    /// <summary>Short phrases need a closer match than long ones.</summary>
    private static double PhraseThreshold(string phrase)
    {
        int len = FuzzyPhrase.Key(phrase).Length;
        return len <= 4 ? 0.9 : len <= 6 ? 0.8 : 0.74;
    }

    /// <summary>Built-in wake variants on top of the user's list, so the default Slovenian/English ones always work.</summary>
    private static readonly string[] BuiltInWakePhrases = { "zbudi se", "wake up", "hey pilot" };

    private static (int end, string? phrase) MatchWakePhrase(List<(string raw, string norm)> tokens, AppConfig config, int maxLeadWords)
    {
        if (tokens.Count == 0) return (-1, null);
        var words = tokens.Select(t => t.norm).ToList();
        int bestEnd = -1;
        string? bestPhrase = null;
        foreach (var phrase in (config.WakePhrases ?? new List<string>()).Concat(BuiltInWakePhrases).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(phrase)) continue;
            int end = FuzzyPhrase.FindPhrase(words, NativeOsController.NormalizeText(phrase), PhraseThreshold(phrase), maxLeadWords);
            if (end >= 0 && (bestEnd < 0 || end < bestEnd)) { bestEnd = end; bestPhrase = phrase; }
        }
        return (bestEnd, bestPhrase);
    }

    private static string StripLeadingFillers(string s)
    {
        s = (s ?? "").Trim().TrimStart(',', '.', '!', '?', ';', ':', '-', '–').Trim();
        string prev;
        do
        {
            prev = s;
            s = Regex.Replace(s, @"^(?:and|then|please|pa|in|prosim|potem|nato|ter|ok|okay|okej|no|ej|hej|hey|pilot)\b[\s,.!?]*", "",
                RegexOptions.IgnoreCase).Trim();
        } while (s != prev && s.Length > 0);
        return s;
    }

    private const string ChainVerbs =
        "open|close|search|google|look up|find|click|double click|right click|press|type|write|go|scroll|switch|minimize|maximize|" +
        "take|set|remind|play|pause|mute|unmute|select|copy|paste|cut|undo|save|zoom|refresh|reload|show|focus|launch|start|move|lock|" +
        "volume|next|previous|snap|print|what|tell|odpri|zapri|poišči|poisci|išči|isci|klikni|pritisni|napiši|napisi|pojdi|premakni|" +
        "preklopi|pomanjšaj|pomanjsaj|povečaj|povecaj|fotografiraj|slikaj|nastavi|opomni|predvajaj|ustavi|utišaj|utisaj|izberi|kopiraj|" +
        "prilepi|izreži|izrezi|razveljavi|shrani|osveži|osvezi|pokaži|pokazi|zaženi|zazeni|zakleni|vtipkaj|natipkaj|pomakni|koliko|povej";

    private static readonly Regex StrongChainSplit = new(
        @"\s*(?:,\s*)?\b(?:and then|and after that|after that|then|in potem|potem pa|potem|in nato|nato|in zatem|zatem|in še|in se)\b\s*,?\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WeakChainSplit = new(
        $@"\s*,?\s+(?:and|in|ter|pa)\s+(?=(?:{ChainVerbs})\b)|\s*,\s*(?=(?:{ChainVerbs})\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Splits a multi-step request into separate commands, or returns null for a single command.
    /// "and"/"in" only splits when both sides start with a command verb, so "search for cats and dogs" stays whole.</summary>
    public static List<string>? SplitChain(string raw, bool strongOnly)
    {
        string s = (raw ?? "").Trim().TrimEnd('.', '!', '?');
        string n = NativeOsController.NormalizeText(s);
        // These carry free text that may legitimately contain "and"/"then".
        if (Regex.IsMatch(n, @"^(?:remind me|opomni me|opomni|set a reminder|nastavi opomnik|type|write|dictate|napiši|napisi|natipkaj|vtipkaj|vpiši|vpisi)\b") ||
            Regex.IsMatch(n, @"^(?:write|compose|draft|send|napiši|napisi|pošlji|poslji)\s+(?:an?\s+)?(?:email|e mail|mail|e pošto|mejl)") ||
            Regex.IsMatch(n, @"^open youtube and search"))
            return null;

        var parts = new List<string>();
        foreach (var strong in StrongChainSplit.Split(s))
        {
            if (string.IsNullOrWhiteSpace(strong)) continue;
            if (strongOnly) { parts.Add(strong.Trim()); continue; }
            foreach (var weak in WeakChainSplit.Split(strong))
                if (!string.IsNullOrWhiteSpace(weak)) parts.Add(weak.Trim().TrimEnd(','));
        }
        if (parts.Count < 2 || parts.Count > 6) return null;
        // The first step must itself be a command, otherwise this is ordinary speech ("I went home then slept").
        if (!Regex.IsMatch(NativeOsController.NormalizeText(parts[0]), $@"^(?:please |prosim |lahko |can you )?(?:{ChainVerbs})\b")) return null;
        return parts;
    }

    private static bool OpensSomething(string part) =>
        Regex.IsMatch(NativeOsController.NormalizeText(part), @"^(?:please |prosim )?(?:open|launch|start|go to|odpri|zaženi|zazeni|pojdi na|new window|new tab)\b");

    private BrainDecision? TryExecuteUniversalAgentWorkflow(string raw, string norm, LocalizedStrings loc)
    {
        // A. GOOGLE DOCS / SHEETS / SLIDES / GMAIL / DRIVE / YOUTUBE / CHATGPT
        if (Regex.IsMatch(norm, @"\b(create|make|new|start|ustvari|nov|neues?|nuevo|nouveau)\b.*\b(google doc|google document|online document)\b") ||
            Regex.IsMatch(norm, @"^(new google doc|open google docs and create a? ?document)$"))
        {
            OpenUrl("https://docs.new");
            return AgentCmd("Created a new Google Document (docs.new)", string.Format(loc.ReplyOpening, "Google Docs"), "VoxPilot is creating a new Google Document...");
        }

        if (Regex.IsMatch(norm, @"\b(open|launch|go to|odpri|otvori|öffne|abrir|ouvrir)\b.*\b(google docs)\b") || norm == "google docs")
        {
            OpenUrl("https://docs.google.com");
            return AgentCmd("Opened Google Docs", string.Format(loc.ReplyOpening, "Google Docs"), "VoxPilot is using Browser to open Google Docs...");
        }

        if (Regex.IsMatch(norm, @"\b(create|make|new|ustvari|nov)\b.*\b(google sheet|spreadsheet|preglednico)\b"))
        {
            OpenUrl("https://sheets.new");
            return AgentCmd("Created a new Google Sheet (sheets.new)", string.Format(loc.ReplyOpening, "Google Sheets"), "VoxPilot is creating a new Google Spreadsheet...");
        }

        if (Regex.IsMatch(norm, @"\b(open|launch|odpri|öffne|abrir)\b.*\b(google sheets)\b"))
        {
            OpenUrl("https://sheets.google.com");
            return AgentCmd("Opened Google Sheets", string.Format(loc.ReplyOpening, "Google Sheets"), "VoxPilot is opening Google Sheets...");
        }

        if (Regex.IsMatch(norm, @"\b(create|make|new)\b.*\b(google slide|presentation|predstavitev)\b"))
        {
            OpenUrl("https://slides.new");
            return AgentCmd("Created a new Google Presentation", string.Format(loc.ReplyOpening, "Google Slides"), "VoxPilot is creating a new Google Presentation...");
        }

        if (Regex.IsMatch(norm, @"\b(open|launch|odpri|öffne|abrir)\b.*\b(gmail|google mail)\b"))
        {
            OpenUrl("https://mail.google.com");
            return AgentCmd("Opened Gmail", string.Format(loc.ReplyOpening, "Gmail"), "VoxPilot is opening Gmail...");
        }

        if (Regex.IsMatch(norm, @"\b(open|launch|odpri|öffne|abrir)\b.*\b(google drive)\b"))
        {
            OpenUrl("https://drive.google.com");
            return AgentCmd("Opened Google Drive", string.Format(loc.ReplyOpening, "Google Drive"), "VoxPilot is opening Google Drive...");
        }

        var ytSearch = Regex.Match(raw, @"^(?:open youtube and search(?: for)?|search youtube for|youtube)\s+(.+)$", RegexOptions.IgnoreCase);
        if (ytSearch.Success)
        {
            string q = ytSearch.Groups[1].Value.Trim();
            OpenUrl($"https://www.youtube.com/results?search_query={Uri.EscapeDataString(q)}");
            return AgentCmd($"Searching YouTube for \"{q}\"", string.Format(loc.ReplyOpening, "YouTube"), $"VoxPilot is searching YouTube for \"{q}\"...");
        }
        if (Regex.IsMatch(norm, @"^(open youtube|launch youtube|odpri youtube)$"))
        {
            OpenUrl("https://www.youtube.com");
            return AgentCmd("Opened YouTube", string.Format(loc.ReplyOpening, "YouTube"), "VoxPilot is opening YouTube...");
        }

        // B. WRITE / COMPOSE / DRAFT AN EMAIL
        var emailMatch = Regex.Match(
            raw,
            @"^(?:write|compose|draft|send|create|make|napiši|pošlji|sastavi|schreibe|verfasse|escribe|rédige)\s+(?:an?\s+|new\s+)?(?:email|e-mail|mail|e-pošto|epošto|mejl|correo|courriel)(?:\s+to\s+(?<to>[^\s]+@[^\s]+|[a-zA-Z0-9_.-]+))?(?:\s+(?:about|subject|glede|betreff|sobre)\s+(?<subj>.+?))?(?:\s+(?:saying|body|text|z vsebino|mit text|diciendo)\s+(?<body>.+))?$",
            RegexOptions.IgnoreCase);
        if (emailMatch.Success)
        {
            string to = emailMatch.Groups["to"].Value.Trim();
            string subj = emailMatch.Groups["subj"].Value.Trim();
            string body = emailMatch.Groups["body"].Value.Trim();

            string gmailCompose = $"https://mail.google.com/mail/?view=cm&fs=1" +
                (!string.IsNullOrEmpty(to) ? $"&to={Uri.EscapeDataString(to)}" : "") +
                (!string.IsNullOrEmpty(subj) ? $"&su={Uri.EscapeDataString(subj)}" : "") +
                (!string.IsNullOrEmpty(body) ? $"&body={Uri.EscapeDataString(body)}" : "");

            OpenUrl(gmailCompose);
            return AgentCmd(
                string.IsNullOrEmpty(subj) ? "Opened new email composer" : $"Drafting email: \"{subj}\"",
                loc.ReplyDraftingEmail,
                "VoxPilot is composing your email...");
        }

        // C. MAKE A NEW FOLDER / "NEW MAP" (Multilingual: folder / map / mapa / ordner / carpeta / dossier / папка)
        var folderMatch = Regex.Match(
            raw,
            @"^(?:make|create|add|new|ustvari|naredi|nova|nov|erstelle|neuer|crear|nueva|créer|nouveau|создай|новая)\s+(?:a\s+)?(?:new\s+)?(?:folder|directory|map|mapa|mapo|ordner|carpeta|dossier|папку|папка)(?:\s+(?:called|named|with name|z imenom|namens|llamada|nommé))?\s*(.*)$",
            RegexOptions.IgnoreCase);
        if (folderMatch.Success)
        {
            string nameRaw = folderMatch.Groups[1].Value.Trim();
            bool onDesktop = Regex.IsMatch(nameRaw, @"\b(on desktop|on the desktop|na namizju|auf dem desktop)\b", RegexOptions.IgnoreCase);
            nameRaw = Regex.Replace(nameRaw, @"\b(on desktop|on the desktop|na namizju|auf dem desktop)\b", "", RegexOptions.IgnoreCase).Trim();
            if (string.IsNullOrWhiteSpace(nameRaw)) nameRaw = "New Folder";

            string createdPath = _os.CreateNewFolder(nameRaw, onDesktop, openAfter: true);
            string dirLeaf = Path.GetFileName(createdPath);
            return AgentCmd(
                $"Created folder \"{dirLeaf}\" ({createdPath})",
                string.Format(loc.ReplyCreatedFolder, dirLeaf),
                $"VoxPilot is creating folder \"{dirLeaf}\"...");
        }

        // D. MAKE A NEW FILE / CREATE A DOCUMENT
        var fileMatch = Regex.Match(
            raw,
            @"^(?:make|create|new|ustvari|naredi|nova|nov|erstelle|neue|neues|crear|nuevo|nueva|créer|nouveau|создай)\s+(?:a\s+)?(?:new\s+)?(?:file|text file|document|note|datoteko|datoteka|dokument|datei|dokument|archivo|documento|fichier|файл|документ)(?:\s+(?:called|named|z imenom|namens|llamado))?\s*(.*)$",
            RegexOptions.IgnoreCase);
        if (fileMatch.Success)
        {
            string rest = fileMatch.Groups[1].Value.Trim();
            bool onDesktop = Regex.IsMatch(rest, @"\b(on desktop|on the desktop|na namizju)\b", RegexOptions.IgnoreCase);
            rest = Regex.Replace(rest, @"\b(on desktop|on the desktop|na namizju)\b", "", RegexOptions.IgnoreCase).Trim();

            string fileName = rest;
            string content = "";
            var contentSplit = Regex.Match(rest, @"^(.+?)\s+(?:saying|with text|with content|z vsebino)\s+(.+)$", RegexOptions.IgnoreCase);
            if (contentSplit.Success)
            {
                fileName = contentSplit.Groups[1].Value.Trim();
                content = contentSplit.Groups[2].Value.Trim();
            }
            if (string.IsNullOrWhiteSpace(fileName)) fileName = $"Document_{DateTime.Now:HHmm}.txt";

            string fullPath = _os.CreateNewFileOrDocument(fileName, content, onDesktop);
            string leaf = Path.GetFileName(fullPath);
            return AgentCmd(
                $"Created & opened \"{leaf}\"",
                string.Format(loc.ReplyCreatedFile, leaf),
                $"VoxPilot is creating document \"{leaf}\"...");
        }

        // E. CONTEXTUAL POINTER COMMANDS ("Open this", "Click that", "Right click this")
        if (Regex.IsMatch(norm, @"^(open this|open that|open here|odpri to|otvori ovo|öffne das|abrir esto|ouvrir ceci)$"))
        {
            _os.PerformMouseClick("left", isDouble: true);
            return AgentCmd("Opened item under cursor (Double-click)", string.Format(loc.ReplyClicked, "item"), "VoxPilot is opening item under cursor...");
        }
        if (Regex.IsMatch(norm, @"^(click this|click that|click here|tap this|klikni to|klikni tukaj|klick das|clic aquí)$"))
        {
            _os.PerformMouseClick("left", isDouble: false);
            return AgentCmd("Clicked at current cursor position", string.Format(loc.ReplyClicked, "here"), "VoxPilot is clicking at pointer...");
        }
        if (Regex.IsMatch(norm, @"^(right click this|right click that|right click here|desni klik tukaj)$"))
        {
            _os.PerformMouseClick("right", isDouble: false);
            return AgentCmd("Right-clicked at cursor", "Right clicked.", "VoxPilot is opening context menu...");
        }

        return null;
    }

    private BrainDecision PerformAutoDictation(string raw, string norm, AppConfig config, FocusContextInfo focus)
    {
        if (Regex.IsMatch(norm, @"^(new line|press enter|enter|nueva línea|neue zeile|nova vrstica)$"))
        {
            _os.ExecuteShortcut("enter");
            return new BrainDecision { Handled = true, ActionCategory = "AutoType", StatusFeedback = "Inserted new line" };
        }
        if (Regex.IsMatch(norm, @"^(new paragraph|nov odstavek|neuer absatz)$"))
        {
            _os.ExecuteShortcut("enter");
            _os.ExecuteShortcut("enter");
            return new BrainDecision { Handled = true, ActionCategory = "AutoType", StatusFeedback = "Inserted new paragraph" };
        }

        string formatted = FormatDictatedText(raw, config.AutoCapitalizeDictation);
        _os.TypeUnicodeString(formatted + " ", pressEnter: false);
        return new BrainDecision
        {
            Handled = true,
            ActionCategory = "AutoType",
            StatusFeedback = $"Auto-typed in {focus.ProcessName}: \"{Truncate(formatted, 38)}\"",
            AgentGlowLabel = $"VoxPilot is typing in {focus.ProcessName}..."
        };
    }

    /// <summary>Spoken punctuation → symbol. Longest phrases first so "question mark" wins over "mark".</summary>
    /// endOnly = the word is also an ordinary word ("period", "pika", "colon"), so it only becomes a symbol
    /// at the very end of the phrase.
    private static readonly (string pattern, string symbol, bool endOnly)[] SpokenPunctuation =
    {
        (@"question mark|vprašaj|vprasaj|fragezeichen|signo de interrogación|point d'interrogation|upitnik", "?", false),
        (@"exclamation mark|exclamation point|klicaj|ausrufezeichen|signo de exclamación|point d'exclamation|uskličnik|usklicnik", "!", false),
        (@"full stop", ".", false),
        (@"period|dot|pika|punkt|punto|točka|tocka", ".", true),
        (@"comma|vejica|vejca|komma|virgule|zarez", ",", false),
        (@"semicolon|semi colon|podpičje|podpicje|semikolon", ";", false),
        (@"dvopičje|dvopicje|doppelpunkt", ":", false),
        (@"colon", ":", true),
        (@"ellipsis|tri pike", "…", false),
        (@"open (?:bracket|parenthesis)|oklepaj", "(", false),
        (@"close (?:bracket|parenthesis)|zaklepaj", ")", false),
        (@"open quote|odpri narekovaj|začni narekovaj", "„", false),
        (@"close quote|end quote|zapri narekovaj|končaj narekovaj", "“", false),
        (@"pomišljaj|pomisljaj", "–", false),
        (@"dash", "–", true),
        (@"hyphen|vezaj", "-", false),
        (@"at sign|afna", "@", false),
        (@"new paragraph|nov odstavek|neuer absatz", "\n\n", false),
        (@"new line|newline|nova vrstica|neue zeile|nueva línea", "\n", false),
        (@"smiley face|smeško|smesko", ":)", false),
    };

    /// <summary>
    /// Turns spoken punctuation into symbols anywhere in the phrase ("kje si vprašaj" → "kje si?",
    /// "wow exclamation mark that's great" → "wow! that's great") and cleans the spacing Whisper leaves
    /// around it ("si ?" / "Question mark." → "?").
    /// </summary>
    public static string FormatDictatedText(string text, bool autoCap)
    {
        string s = (text ?? "").Trim();
        if (s.Length == 0) return s;

        foreach (var (pattern, symbol, endOnly) in SpokenPunctuation)
        {
            // Whisper often adds its own punctuation/capitals around the spoken word: "Question mark."
            string re = endOnly
                ? $@"[,.]?\s+\b(?:{pattern})\b[.,!?]*\s*$"
                : $@"[,.]?\s*\b(?:{pattern})\b[.,!?]*";
            s = Regex.Replace(s, re, _ => "\u0001" + symbol + "\u0002", RegexOptions.IgnoreCase);
        }

        // Spacing: no space before closing punctuation, one space after it (except line breaks / brackets).
        s = Regex.Replace(s, "\\s*\u0001([?!.,;:…)\u201C])\u0002\\s*", "$1 ");
        s = Regex.Replace(s, "\\s*\u0001([(\u201E])\u0002\\s*", " $1");
        s = Regex.Replace(s, "\\s*\u0001([–@-])\u0002\\s*", m => m.Groups[1].Value == "@" ? "@" : $" {m.Groups[1].Value} ");
        s = Regex.Replace(s, "\\s*\u0001(\n+)\u0002\\s*", "$1");
        s = Regex.Replace(s, "\\s*\u0001(:\\))\u0002\\s*", " $1 ");
        s = s.Replace("\u0001", "").Replace("\u0002", "");
        s = Regex.Replace(s, @"([?!.,;:])\s*\1+", "$1");          // "??" "?." duplicates from Whisper
        s = Regex.Replace(s, @"([?!])\s*[.,]", "$1");
        s = Regex.Replace(s, @"[ \t]{2,}", " ").Trim(' ', '\t');

        if (autoCap)
        {
            // Capitalize the first letter and the first letter after . ! ? or a new line.
            s = Regex.Replace(s, @"(^|[.!?]\s+|\n)(\p{Ll})", m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
        }
        return s;
    }

    /// <param name="norm">The canonical command from <see cref="CommandCanonicalizer"/>.</param>
    /// <param name="exactOnly">Skip open-ended commands ("open X", "search X", "click X") — used in dictation mode.</param>
    private BrainDecision? TryExecuteExplicitSystemCommand(string raw, string norm, LocalizedStrings loc, bool exactOnly = false)
    {
        // 0a. Tabs
        if (norm == "close tab")
            return AgentCmd(_os.CloseTabs(1), "", "VoxPilot is closing the tab...");
        if (norm == "close all tabs")
            return AgentCmd(_os.CloseAllTabs(), "", "VoxPilot is closing all tabs...");
        var closeN = Regex.Match(norm, @"^close (\d+) tabs?$");
        if (closeN.Success)
            return AgentCmd(_os.CloseTabs(int.Parse(closeN.Groups[1].Value)), "", "VoxPilot is closing tabs...");

        // 0b. Close the app / window the user is working in
        if (norm is "close app" or "close window" or "close this window" or "zapri okno" or "fenster schließen" or "cerrar ventana")
            return AgentCmd(_os.CloseActiveApp(), "", "VoxPilot is closing the active app...");

        if (!exactOnly)
        {
            var closeNamed = Regex.Match(norm, @"^(?:close app named|close|quit|exit)\s+(?!tab\b|tabs\b|grid\b|numbers\b|overlay\b)(.+)$");
            if (closeNamed.Success)
            {
                string what = Regex.Replace(closeNamed.Groups[1].Value, @"^(?:the|app|program|aplikacijo|program)\s+", "").Trim();
                return AgentCmd(_os.CloseAppByName(what), "", $"VoxPilot is closing {what}...");
            }
        }

        // 0c. Links & search results in the browser
        var linkN = Regex.Match(norm, @"^(click link|open result) (\d+)$");
        if (linkN.Success)
        {
            int n = int.Parse(linkN.Groups[2].Value);
            string msg = _os.ClickLinkByIndex(n, resultsOnly: linkN.Groups[1].Value == "open result");
            return AgentCmd(msg, "", $"VoxPilot is opening link #{n}...");
        }
        if (!exactOnly)
        {
            var linkText = Regex.Match(norm, @"^click link (.+)$");
            if (linkText.Success)
            {
                string t = linkText.Groups[1].Value;
                if (_os.TryClickLinkByText(t, out string lm) || _os.TryClickElementByName(t, out lm))
                    return AgentCmd(lm, string.Format(loc.ReplyClicked, t), $"VoxPilot is clicking link \"{t}\"...");
                return new BrainDecision { Handled = false, ActionCategory = "Unmatched", StatusFeedback = $"No link matching \"{t}\"" };
            }
        }

        // 0d. Camera & screenshots
        if (norm == "take photo")
            return AgentCmd(_os.TakeCameraPhoto(), "", "VoxPilot is taking a photo with the camera...");
        if (norm == "take screenshot")
            return AgentCmd(_os.CaptureScreenshot(), "", "VoxPilot is capturing a screenshot...");

        // 0e. Mouse movement
        var mouseRel = Regex.Match(norm, @"^move mouse (up|down|left|right) (\d+)$");
        if (mouseRel.Success)
        {
            string d = mouseRel.Groups[1].Value;
            int px = Math.Clamp(int.Parse(mouseRel.Groups[2].Value), 5, 2000);
            int dx = d == "left" ? -px : d == "right" ? px : 0;
            int dy = d == "up" ? -px : d == "down" ? px : 0;
            return AgentCmd(_os.MoveMouseSmooth(dx, dy), "", "VoxPilot is moving the cursor...");
        }
        var mouseAbs = Regex.Match(norm, @"^move mouse to (.+)$");
        if (mouseAbs.Success)
            return AgentCmd(_os.MoveMouseToNamedPosition(mouseAbs.Groups[1].Value), "", "VoxPilot is moving the cursor...");

        // A. Launch App
        var openMatch = exactOnly ? Match.Empty : Regex.Match(norm, @"^(?:open|launch|start|run|abrir|abre|öffne|öffnen|ouvrir|apri|odpri|zaženi|otvori|открой|запусти)\s+(.+)$");
        if (openMatch.Success)
        {
            string targetQuery = Regex.Replace(openMatch.Groups[1].Value, @"\b(app|application|program|the)\b", "").Trim();
            if (targetQuery == "new tab")
            {
                string r = _os.ExecuteShortcut("new_tab");
                return AgentCmd(r, "", "VoxPilot is opening a new browser tab...");
            }

            var matchedApp = _os.FindBestMatchingApp(targetQuery, allowSoundAlike: true);
            if (matchedApp != null)
            {
                string r = _os.LaunchDiscoveredApp(matchedApp);
                return AgentCmd(r, string.Format(loc.ReplyOpening, matchedApp.Name), $"VoxPilot is using {matchedApp.Name}...");
            }

            if (targetQuery.Contains('.') && !targetQuery.Contains(' '))
            {
                OpenUrl("https://" + targetQuery);
                return AgentCmd($"Opened {targetQuery}", string.Format(loc.ReplyOpening, targetQuery), $"VoxPilot is opening {targetQuery}...");
            }

            if (!targetQuery.Contains(' '))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(targetQuery) { UseShellExecute = true });
                    return AgentCmd($"Launched {targetQuery}", string.Format(loc.ReplyOpening, targetQuery), $"VoxPilot is launching {targetQuery}...");
                }
                catch { }
            }

            // Not an installed app: a link with that name on screen ("open downloads", "odpri prijava")?
            if (_os.TryClickLinkByText(targetQuery, out string openedLink))
                return AgentCmd(openedLink, string.Format(loc.ReplyOpening, targetQuery), $"VoxPilot is opening \"{targetQuery}\"...");

            return new BrainDecision
            {
                Handled = false,
                ActionCategory = "Unmatched",
                StatusFeedback = $"App not found: \"{targetQuery}\""
            };
        }

        // B. Web Search
        var searchMatch = exactOnly ? Match.Empty : Regex.Match(raw, @"^(?:search(?:\s+web|\s+google)?\s+for|google|buscar|suche nach|poišči|pretraži|найди)\s+(.+)$", RegexOptions.IgnoreCase);
        if (!searchMatch.Success && !exactOnly) searchMatch = Regex.Match(norm, @"^search for (.+)$");
        if (searchMatch.Success)
        {
            string q = searchMatch.Groups[1].Value.Trim().TrimEnd('.', '?', '!');
            OpenUrl($"https://www.google.com/search?q={Uri.EscapeDataString(q)}");
            return AgentCmd($"Searched web for \"{q}\"", string.Format(loc.ReplyOpening, q), $"VoxPilot is searching Google for \"{q}\"...");
        }

        // C. Click UI Element by Name or Zone
        var zoneClick = Regex.Match(norm, @"^(?:click|tap|klik)\s+(?:zone|grid|box|polje)\s+([1-9])$");
        if (zoneClick.Success)
        {
            int z = int.Parse(zoneClick.Groups[1].Value);
            return AgentCmd(_os.ExecuteMouseZone(z, true), string.Format(loc.ReplyClicked, z), $"VoxPilot is clicking zone {z}...");
        }

        if (Regex.IsMatch(norm, @"^(double click|doble clic|doppelklick|dvojni klik|двойной клик)$"))
        {
            _os.PerformMouseClick("left", true);
            return AgentCmd("Double-clicked", "", "VoxPilot is double-clicking...");
        }
        if (Regex.IsMatch(norm, @"^(right click|clic derecho|rechtsklick|desni klik|правый клик)$"))
        {
            _os.PerformMouseClick("right", false);
            return AgentCmd("Right-clicked", "", "VoxPilot is right-clicking...");
        }
        if (Regex.IsMatch(norm, @"^(click|left click|klik|klick|клик)$"))
        {
            _os.PerformMouseClick("left", false);
            return AgentCmd("Clicked mouse", "", "VoxPilot is clicking...");
        }

        var clickNamed = exactOnly ? Match.Empty : Regex.Match(raw, @"^(?:click|press|tap|klikni|drücke|haz clic en|clique sur)\s+(?:on\s+)?(.+)$", RegexOptions.IgnoreCase);
        if (!clickNamed.Success && !exactOnly) clickNamed = Regex.Match(norm, @"^click\s+(?:on\s+)?(?:the\s+)?(.+)$");
        if (clickNamed.Success)
        {
            string target = clickNamed.Groups[1].Value.Trim().TrimEnd('.', '!', '?');
            string tNorm = NativeOsController.NormalizeText(target);
            if (tNorm is "enter" or "escape" or "tab" or "backspace" or "delete" or "space")
            {
                return AgentCmd(_os.ExecuteShortcut(tNorm), "", $"VoxPilot is pressing {tNorm}...");
            }
            if (_os.TryClickElementByName(target, out string msg) || _os.TryClickLinkByText(target, out msg))
            {
                return AgentCmd(msg, string.Format(loc.ReplyClicked, target), $"VoxPilot is clicking \"{target}\"...");
            }
            return new BrainDecision { Handled = false, ActionCategory = "Unmatched", StatusFeedback = $"Nothing on screen called \"{target}\"" };
        }

        // D. Scroll
        if (Regex.IsMatch(norm, @"^(scroll down|desplazar abajo|nach unten scrollen|прокрути вниз)$"))
        {
            _os.EnsureExternalWindowFocused();
            _os.ScrollMouse(-480);
            return AgentCmd("Scrolled down", "", "VoxPilot is scrolling down...");
        }
        if (Regex.IsMatch(norm, @"^(scroll up|desplazar arriba|nach oben scrollen|прокрути вверх)$"))
        {
            _os.EnsureExternalWindowFocused();
            _os.ScrollMouse(480);
            return AgentCmd("Scrolled up", "", "VoxPilot is scrolling up...");
        }

        // E. Window Management
        if (Regex.IsMatch(norm, @"^(show desktop|minimize all|pokaži namizje|mostrar escritorio|desktop anzeigen)$"))
            return AgentCmd(_os.ExecuteWindowCommand("show_desktop"), "", "VoxPilot is showing the desktop...");
        if (Regex.IsMatch(norm, @"^(switch window|next window|alt tab|preklopi okno|fenster wechseln)$"))
            return AgentCmd(_os.ExecuteWindowCommand("switch_window"), "", "VoxPilot is switching active window...");
        if (Regex.IsMatch(norm, @"^(snap left|window left|fenster links|pripni levo)$"))
            return AgentCmd(_os.ExecuteWindowCommand("snap_left"), loc.ReplySnapLeft, "VoxPilot is snapping window left...");
        if (Regex.IsMatch(norm, @"^(snap right|window right|fenster rechts|pripni desno)$"))
            return AgentCmd(_os.ExecuteWindowCommand("snap_right"), loc.ReplySnapRight, "VoxPilot is snapping window right...");
        if (Regex.IsMatch(norm, @"^(maximize|maximize window|full screen|povečaj okno|maximieren)$"))
            return AgentCmd(_os.ExecuteWindowCommand("maximize"), "", "VoxPilot is maximizing window...");
        if (Regex.IsMatch(norm, @"^(minimize|minimize window|pomanjšaj okno|minimieren)$"))
            return AgentCmd(_os.ExecuteWindowCommand("minimize"), "", "VoxPilot is minimizing window...");
        if (Regex.IsMatch(norm, @"^(close window|close this window|zapri okno|fenster schließen|cerrar ventana)$"))
            return AgentCmd(_os.ExecuteWindowCommand("close"), "", "VoxPilot is closing window...");

        var focusWin = exactOnly ? Match.Empty : Regex.Match(norm, @"^(?:focus|switch to|bring up|go to)\s+(.+)$");
        if (focusWin.Success)
        {
            string t = focusWin.Groups[1].Value.Trim();
            string res = _os.ExecuteWindowCommand("focus", t);
            if (!res.StartsWith("No matching"))
                return AgentCmd(res, "", $"VoxPilot is focusing {t}...");
        }

        // F. Media, Volume & Shortcuts
        if (norm == "bildschirmfoto")
            return AgentCmd(_os.CaptureScreenshot(), "", "VoxPilot is capturing a screenshot...");

        (string pattern, string shortcut)[] shortcuts =
        {
            (@"^(volume up|louder|glasneje|lauter|subir volumen|громче)$", "volume_up"),
            (@"^(volume down|quieter|softer|tišje|leiser|bajar volumen|тише)$", "volume_down"),
            (@"^(mute|unmute|toggle mute|utišaj|stumm|silenciar)$", "volume_mute"),
            (@"^(play|pause|play pause|resume music|pause music|predvajaj)$", "media_play_pause"),
            (@"^(next track|next song|skip song|naslednja pesem)$", "media_next"),
            (@"^(previous track|previous song|prejšnja pesem)$", "media_prev"),
            (@"^(copy|copy selection|kopiraj|kopieren|copiar)$", "copy"),
            (@"^(paste|paste clipboard|prilepi|einfügen|pegar)$", "paste"),
            (@"^(cut|cut selection|izreži|ausschneiden|cortar)$", "cut"),
            (@"^(undo|undo that|razveljavi|rückgängig|deshacer)$", "undo"),
            (@"^(redo|rehacer|wiederholen)$", "redo"),
            (@"^(save|save file|shrani|speichern|guardar)$", "save"),
            (@"^(select all|izberi vse|alles auswählen|seleccionar todo)$", "select_all"),
            (@"^(new tab|nov zavihek|neuer tab|nueva pestaña)$", "new_tab"),
            (@"^(close tab|zapri zavihek|tab schließen|cerrar pestaña)$", "close_tab"),
            (@"^(next tab|switch tab)$", "next_tab"),
            (@"^(previous tab)$", "previous_tab"),
            (@"^(reopen tab)$", "reopen_tab"),
            (@"^(go back)$", "go_back"),
            (@"^(go forward)$", "go_forward"),
            (@"^(address bar)$", "address_bar"),
            (@"^(zoom in)$", "zoom_in"),
            (@"^(zoom out)$", "zoom_out"),
            (@"^(page down)$", "page_down"),
            (@"^(page up)$", "page_up"),
            (@"^(go top)$", "go_top"),
            (@"^(go bottom)$", "go_bottom"),
            (@"^(new window)$", "new_window"),
            (@"^(print)$", "print"),
            (@"^(bold)$", "bold"),
            (@"^(italic)$", "italic"),
            (@"^(underline)$", "underline"),
            (@"^(press space)$", "space"),
            (@"^(refresh|reload page|neu laden)$", "refresh"),
            (@"^(press enter|new line)$", "enter"),
            (@"^(press escape|escape)$", "escape"),
            (@"^(press tab)$", "tab"),
            (@"^(backspace)$", "backspace"),
            (@"^(delete word|delete the last word|delete last word)$", "delete_word"),
            (@"^(delete selection|press delete|izbriši|izbrisi)$", "delete"),
            (@"^(start menu|open start)$", "start_menu"),
            (@"^(task view)$", "task_view"),
            (@"^(lock computer|lock pc|lock screen|zakleni računalnik)$", "lock_pc")
        };

        foreach (var (pattern, sc) in shortcuts)
        {
            if (Regex.IsMatch(norm, pattern))
            {
                string detail = _os.ExecuteShortcut(sc);
                return AgentCmd(detail, "", $"VoxPilot is executing {detail.ToLowerInvariant()}...");
            }
        }

        return null;
    }

    private string RunMacro(VoiceMacro macro)
    {
        switch (macro.ActionType)
        {
            case "LaunchApp":
                var app = _os.FindBestMatchingApp(macro.Target);
                if (app != null) return _os.LaunchDiscoveredApp(app);
                Process.Start(new ProcessStartInfo(macro.Target) { UseShellExecute = true });
                return $"Launched {macro.Target}";
            case "OpenUrl":
                OpenUrl(macro.Target);
                return $"Opened {macro.Target}";
            case "Shortcut":
                return _os.ExecuteShortcut(macro.Target.ToLowerInvariant());
            case "TypeText":
                _os.TypeUnicodeString(macro.Target, false);
                return "Typed macro text";
            case "Shell":
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c {macro.Target}") { CreateNoWindow = true, UseShellExecute = false });
                return $"Executed {macro.Phrase}";
            default:
                return $"Executed {macro.Phrase}";
        }
    }

    private static void OpenUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static BrainDecision AgentCmd(string status, string talkback, string glowLabel) => new()
    {
        Handled = true,
        ActionCategory = "Command",
        StatusFeedback = status,
        TalkbackText = talkback,
        AgentGlowLabel = glowLabel
    };

    private static int? TryParseSpokenNumber(string norm)
    {
        norm = Regex.Replace(norm, @"^(?:click|number|badge|zone|box|tap|klikni|številka)\s+", "").Trim();
        if (int.TryParse(norm, out int n)) return n;
        var words = new System.Collections.Generic.Dictionary<string, int>
        {
            ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5,
            ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10,
            ["ena"] = 1, ["dva"] = 2, ["tri"] = 3, ["štiri"] = 4, ["pet"] = 5,
            ["eins"] = 1, ["zwei"] = 2, ["drei"] = 3, ["vier"] = 4, ["fünf"] = 5,
            ["uno"] = 1, ["dos"] = 2, ["tres"] = 3, ["cuatro"] = 4, ["cinco"] = 5
        };
        return words.TryGetValue(norm, out int wn) ? wn : null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
