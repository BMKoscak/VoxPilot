using System;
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

    public SmartVoiceBrain(NativeOsController os)
    {
        _os = os;
    }

    public BrainDecision ProcessUtterance(string rawTranscript, ListeningState currentState, AppConfig config, FocusContextInfo focus)
    {
        string trimmed = (rawTranscript ?? "").Trim();
        string norm = NativeOsController.NormalizeText(trimmed);
        var loc = UiLocalizationService.Get(config.EffectiveUiLanguage);

        if (string.IsNullOrWhiteSpace(norm))
        {
            return new BrainDecision { Handled = false };
        }

        // ==========================================================
        // 1. STANDBY MODE GATE
        // ==========================================================
        if (currentState == ListeningState.Standby)
        {
            foreach (var wake in config.WakePhrases)
            {
                string wNorm = NativeOsController.NormalizeText(wake);
                if (string.IsNullOrEmpty(wNorm)) continue;

                if (norm == wNorm)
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

                if (norm.StartsWith(wNorm + " "))
                {
                    string remainder = trimmed.Substring(Math.Min(trimmed.Length, wake.Length)).Trim();
                    remainder = Regex.Replace(remainder, @"^(?:and|please|pa|,)\s+", "", RegexOptions.IgnoreCase).Trim();
                    var followUp = ProcessUtterance(remainder, ListeningState.Listening, config, focus);
                    followUp.NewListeningState = ListeningState.Listening;
                    return followUp;
                }
            }

            return new BrainDecision
            {
                Handled = false,
                ActionCategory = "StandbyIgnored",
                StatusFeedback = $"{loc.Standby} (\"{Truncate(trimmed, 26)}\")"
            };
        }

        // ==========================================================
        // 2. GO TO STANDBY / SLEEP
        // ==========================================================
        foreach (var sleep in config.StandbyPhrases)
        {
            string sNorm = NativeOsController.NormalizeText(sleep);
            if (!string.IsNullOrEmpty(sNorm) && norm == sNorm)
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

        // ==========================================================
        // 4. MODE SWITCHING
        // ==========================================================
        if (Regex.IsMatch(norm, @"^(smart mode|auto mode|smart context)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", NewContextMode = ContextMode.Auto,
                StatusFeedback = "Smart Auto Context enabled", TalkbackText = loc.ReplyAwake
            };
        }
        if (Regex.IsMatch(norm, @"^(dictation mode|dictation only|force dictation|start dictation|modo dictado|diktiermodus|način narekovanja)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", NewContextMode = ContextMode.DictationOnly,
                StatusFeedback = "Dictation-Only Mode", TalkbackText = "Dictation mode."
            };
        }
        if (Regex.IsMatch(norm, @"^(command mode|commands only|stop dictation|modo comando|befehlsmodus|ukazni način)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", NewContextMode = ContextMode.CommandOnly,
                StatusFeedback = "Command-Only Mode", TalkbackText = "Command mode."
            };
        }

        // ==========================================================
        // 5. SCREEN OVERLAYS (UI Numbers & 9-Zone Mouse Grid)
        // ==========================================================
        if (Regex.IsMatch(norm, @"^(show numbers|numbers|number overlay|display numbers|pokaži številke|nummern anzeigen|mostrar números)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.ShowNumbers,
                StatusFeedback = loc.ReplyNumbersUp, TalkbackText = loc.ReplyNumbersUp,
                AgentGlowLabel = "VoxPilot is inspecting clickable UI controls..."
            };
        }
        if (Regex.IsMatch(norm, @"^(show grid|mouse grid|grid|open grid|pokaži mrežo|raster anzeigen|mostrar cuadrícula)$"))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.ShowGrid,
                StatusFeedback = loc.ReplyGridUp, TalkbackText = loc.ReplyGridUp,
                AgentGlowLabel = "VoxPilot is projecting the screen mouse grid..."
            };
        }
        if (Regex.IsMatch(norm, @"^(hide numbers|hide grid|close overlay|cancel overlay|hide|skrij)$") &&
            (IsNumbersOverlayVisible || IsGridOverlayVisible))
        {
            return new BrainDecision
            {
                Handled = true, ActionCategory = "Command", OverlayChange = OverlayRequest.HideAll,
                StatusFeedback = "Hid screen overlay"
            };
        }

        int? spokenNumber = TryParseSpokenNumber(norm);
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
        var universal = TryExecuteUniversalAgentWorkflow(trimmed, norm, loc);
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
        if (Regex.IsMatch(norm, @"^(scratch that|delete last|undo dictation|erase that|izbriši zadnje|lösche das|borrar eso)$"))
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

        var explicitType = Regex.Match(trimmed, @"^(?:type|write|dictate|input|escribe|schreibe|écris|napiši|upisi|напиши)\s+(.+)$", RegexOptions.IgnoreCase);
        if (explicitType.Success && !Regex.IsMatch(norm, @"^(?:write|napiši|escribe|schreibe|écris)\s+(?:an?\s+)?(?:email|e mail|mail|e pošto|mejl)"))
        {
            string body = explicitType.Groups[1].Value.Trim();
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
            return PerformAutoDictation(trimmed, norm, config, focus);
        }

        // ==========================================================
        // 9. CUSTOM USER MACROS
        // ==========================================================
        foreach (var macro in config.CustomMacros)
        {
            if (!macro.Enabled) continue;
            string mNorm = NativeOsController.NormalizeText(macro.Phrase);
            if (!string.IsNullOrEmpty(mNorm) && norm == mNorm)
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
        // 10. HIGH-CONFIDENCE SYSTEM COMMANDS
        // ==========================================================
        var sysDecision = TryExecuteExplicitSystemCommand(trimmed, norm, loc);
        if (sysDecision != null) return sysDecision;

        // ==========================================================
        // 11. SMART CONTEXT AUTO-ROUTING
        // ==========================================================
        if (config.ContextMode == ContextMode.Auto && focus.IsTextInputFocused)
        {
            return PerformAutoDictation(trimmed, norm, config, focus);
        }

        var bareApp = _os.FindBestMatchingApp(norm);
        if (bareApp != null && norm.Split(' ').Length <= 4)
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

        if (_os.TryClickElementByName(trimmed, out string clickedUi))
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
            StatusFeedback = $"Heard \"{Truncate(trimmed, 38)}\""
        };
    }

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

    private static string FormatDictatedText(string text, bool autoCap)
    {
        string s = text.Trim();
        s = Regex.Replace(s, @"\s+\b(period|pika|punkt|punto)$", ".", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+\b(comma|vejica|komma|coma)$", ",", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+\b(question mark|vprašaj|fragezeichen)$", "?", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+\b(exclamation(?: mark| point)|klicaj|ausrufezeichen)$", "!", RegexOptions.IgnoreCase);

        if (autoCap && s.Length > 0 && char.IsLetter(s[0]))
        {
            s = char.ToUpper(s[0]) + s[1..];
        }
        return s;
    }

    private BrainDecision? TryExecuteExplicitSystemCommand(string raw, string norm, LocalizedStrings loc)
    {
        // A. Launch App
        var openMatch = Regex.Match(norm, @"^(?:open|launch|start|run|abrir|abre|öffne|öffnen|ouvrir|apri|odpri|zaženi|otvori|открой|запусти)\s+(.+)$");
        if (openMatch.Success)
        {
            string targetQuery = Regex.Replace(openMatch.Groups[1].Value, @"\b(app|application|program|the)\b", "").Trim();
            if (targetQuery == "new tab")
            {
                string r = _os.ExecuteShortcut("new_tab");
                return AgentCmd(r, "", "VoxPilot is opening a new browser tab...");
            }

            var matchedApp = _os.FindBestMatchingApp(targetQuery);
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

            try
            {
                Process.Start(new ProcessStartInfo(targetQuery) { UseShellExecute = true });
                return AgentCmd($"Launched {targetQuery}", string.Format(loc.ReplyOpening, targetQuery), $"VoxPilot is launching {targetQuery}...");
            }
            catch
            {
                return new BrainDecision
                {
                    Handled = false,
                    ActionCategory = "Unmatched",
                    StatusFeedback = $"App not found: \"{targetQuery}\""
                };
            }
        }

        // B. Web Search
        var searchMatch = Regex.Match(raw, @"^(?:search(?:\s+web|\s+google)?\s+for|google|buscar|suche nach|poišči|pretraži|найди)\s+(.+)$", RegexOptions.IgnoreCase);
        if (searchMatch.Success)
        {
            string q = searchMatch.Groups[1].Value.Trim();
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

        var clickNamed = Regex.Match(raw, @"^(?:click|press|tap|klikni|drücke|haz clic en|clique sur)\s+(?:on\s+)?(.+)$", RegexOptions.IgnoreCase);
        if (clickNamed.Success)
        {
            string target = clickNamed.Groups[1].Value.Trim();
            string tNorm = NativeOsController.NormalizeText(target);
            if (tNorm is "enter" or "escape" or "tab" or "backspace" or "delete")
            {
                return AgentCmd(_os.ExecuteShortcut(tNorm), "", $"VoxPilot is pressing {tNorm}...");
            }
            if (_os.TryClickElementByName(target, out string msg))
            {
                return AgentCmd(msg, string.Format(loc.ReplyClicked, target), $"VoxPilot is clicking \"{target}\"...");
            }
        }

        // D. Scroll & Mouse Move
        if (Regex.IsMatch(norm, @"^(scroll down|desplazar abajo|nach unten scrollen|pomakni dol|прокрути вниз)$"))
        {
            _os.ScrollMouse(-440);
            return AgentCmd("Scrolled down", "", "VoxPilot is scrolling down...");
        }
        if (Regex.IsMatch(norm, @"^(scroll up|desplazar arriba|nach oben scrollen|pomakni gor|прокрути вверх)$"))
        {
            _os.ScrollMouse(440);
            return AgentCmd("Scrolled up", "", "VoxPilot is scrolling up...");
        }

        var moveMouse = Regex.Match(norm, @"^(?:move\s+)?(?:mouse|cursor|miška)\s+(up|down|left|right|gor|dol|levo|desno)(?:\s+(\d+))?$");
        if (moveMouse.Success)
        {
            string d = moveMouse.Groups[1].Value;
            int px = moveMouse.Groups[2].Success ? Math.Clamp(int.Parse(moveMouse.Groups[2].Value), 10, 1200) : 150;
            int dx = (d is "left" or "levo") ? -px : (d is "right" or "desno") ? px : 0;
            int dy = (d is "up" or "gor") ? -px : (d is "down" or "dol") ? px : 0;
            return AgentCmd(_os.MoveMouseRelative(dx, dy), "", "VoxPilot is moving cursor...");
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

        var focusWin = Regex.Match(norm, @"^(?:focus|switch to|bring up|preklopi na)\s+(.+)$");
        if (focusWin.Success)
        {
            string t = focusWin.Groups[1].Value.Trim();
            return AgentCmd(_os.ExecuteWindowCommand("focus", t), "", $"VoxPilot is focusing {t}...");
        }

        // F. Screenshots, Media, Volume & Shortcuts
        if (Regex.IsMatch(norm, @"\b(take screenshot|take a screenshot|screenshot|posnetek zaslona|bildschirmfoto)\b"))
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
            (@"^(refresh|reload page|osveži|neu laden)$", "refresh"),
            (@"^(press enter|new line)$", "enter"),
            (@"^(press escape|escape)$", "escape"),
            (@"^(press tab)$", "tab"),
            (@"^(backspace)$", "backspace"),
            (@"^(delete selection|press delete|izbriši)$", "delete"),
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
