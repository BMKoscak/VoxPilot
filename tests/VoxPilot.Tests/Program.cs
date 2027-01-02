using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;

if (args is ["--voice", ..]) return await VoiceEval.RunAsync(args[1], args.ElementAtOrDefault(2) ?? "whisper-base", args.ElementAtOrDefault(3) ?? "");

int passed = 0;
var failures = new List<string>();

void Check(string name, bool ok, string detail = "")
{
    if (ok) { passed++; return; }
    failures.Add($"{name}{(detail.Length > 0 ? $"  ->  {detail}" : "")}");
}
void Equal<T>(string name, T expected, T actual) => Check(name, Equals(expected, actual), $"expected {expected}, got {actual}");

string data = Directory.CreateTempSubdirectory("voxpilot-tests").FullName;
Environment.SetEnvironmentVariable("VOXPILOT_DATA_DIR", data);

// ---------------------------------------------------------------- Commands, English and Slovenian
(BrainDecision Decision, FakeWindows Os, SmartVoiceBrain Brain) Say(string text, bool textField = false, ListeningState state = ListeningState.Listening, AppConfig? config = null)
{
    var os = new FakeWindows();
    var brain = new SmartVoiceBrain(os, data);
    config ??= new AppConfig { AutoLanguages = ["en", "sl"] };
    config.LastDetectedLanguage = SpeechText.GuessEnglishOrSlovenian(text) ?? "en";
    var d = brain.ProcessUtterance(text, state, config, new FocusContextInfo { ProcessName = "chrome", IsTextInputFocused = textField });
    return (d, os, brain);
}

(string Say, string Expect)[] commands =
[
    ("Open Chrome.", "launch Google Chrome"), ("Odpri Chrome.", "launch Google Chrome"), ("open code", "launch Visual Studio Code"), ("Odpri beležnico", "launch Notepad"),
    ("Close Chrome", "close-app chrome"), ("Zapri Chrome", "close-app chrome"),
    ("Open a new tab", "key new_tab"), ("Odpri nov zavihek", "key new_tab"), ("Close tab", "close-tabs 1"), ("Zapri zavihek.", "close-tabs 1"),
    ("Next tab", "key next_tab"), ("Naslednji zavihek", "key next_tab"),
    ("Search for recipes", "open https://www.google.com/search?q=recipes"), ("Poišči recepte", "open https://www.google.com/search?q=recepte"),
    ("Scroll down", "scroll down"), ("Pomakni dol", "scroll down"), ("Scroll up", "scroll up"), ("Go back", "key go_back"), ("Pojdi nazaj", "key go_back"),
    ("Click the first link", "link 1"), ("Klikni na prvo povezavo", "link 1"), ("Klikni na tretjo povezavo", "link 3"), ("Zoom in", "key zoom_in"), ("Približaj", "key zoom_in"),
    ("Snap left", "window snap_left"), ("Pripni levo", "window snap_left"), ("Snap right", "window snap_right"), ("Maximize", "window maximize"), ("Povečaj okno", "window maximize"),
    ("Minimize", "window minimize"), ("Pomanjšaj okno", "window minimize"), ("Show desktop", "window show_desktop"), ("Pokaži namizje", "window show_desktop"),
    ("Switch window", "window switch_window"), ("Preklopi okno", "window switch_window"), ("Lock the computer", "key lock_pc"), ("Zakleni računalnik", "key lock_pc"),
    ("Right click", "click right"), ("Desni klik", "click right"), ("Double click", "click left double"), ("Move the mouse up", "mouse 0 -1"), ("Premakni miško gor", "mouse 0 -1"),
    ("Type hello world", "type Hello world "), ("Scratch that", "scratch"), ("Izbriši zadnje", "scratch"), ("New line", "key enter"), ("Nova vrstica", "key enter"),
    ("Copy", "key copy"), ("Kopiraj", "key copy"), ("Undo", "key undo"), ("Razveljavi", "key undo"), ("Select all", "key select_all"),
    ("Make a new folder called Designs", "folder Designs"), ("Ustvari mapo Slike", "folder Slike"), ("Create a file notes.txt", "file notes.txt"), ("Ustvari datoteko zapiski.txt", "file zapiski.txt"),
    ("Create a Google Doc", "open https://docs.new"), ("Ustvari nov Google dokument", "open https://docs.new"), ("Take a screenshot", "screenshot"), ("Naredi posnetek zaslona", "screenshot"),
    ("Volume up", "key volume_up"), ("Povečaj glasnost", "key volume_up"), ("Mute", "key volume_mute"), ("Utišaj zvok", "key volume_mute"), ("Next song", "key media_next"), ("Naslednja pesem", "key media_next"),
    // What Whisper makes of hurried Slovenian
    ("Od pribeležnice", "launch Notepad"), ("Pojšči recepte", "open https://www.google.com/search?q=recepte"), ("Naridi postnitek za slona", "screenshot"), ("Odprj belježnico", "launch Notepad"),
    ("Odprinav zavihek.", "key new_tab"), ("Odprinor zavihek.", "key new_tab"), ("Odpri zavihek", "key new_tab"), ("Open a tab", "key new_tab"),
    ("Pojihči recepte.", "open https://www.google.com/search?q=recepte"),
];
foreach (var (say, expect) in commands)
{
    var (d, os, _) = Say(say);
    Check($"command \"{say}\"", d.Handled && os.Last == expect, $"expected \"{expect}\", got \"{string.Join(" | ", os.Calls)}\" ({d.ActionCategory}: {d.StatusFeedback})");
}

foreach (string heard in new[] { "Od pribeli inica.", "Od pribele inica.", "Od pribiležnica.", "Od pribelenica.", "Od pribeležnicu.", "Po tribe ležnica.", "Od pribelejnice." })
    Equal($"torn apart \"{heard}\"", "launch Notepad", Say(heard).Os.Last);
foreach (string heard in new[] { "Odprinol zaviše.", "Oprim nav za vihem.", "Odpri Odpri nov zavihe.", "Od pri nozu vih.", "Odpri na uza viheb." })
    Equal($"torn apart \"{heard}\"", "key new_tab", Say(heard).Os.Last);
foreach (string heard in new[] { "Pokažište vylke.", "Pokazžište Vilke.", "Pokazis te Vilke." })
    Equal($"torn apart \"{heard}\"", OverlayRequest.ShowNumbers, Say(heard).Decision.OverlayChange);
foreach (string other in new[] { "Pokaži novi link", "Odpri nove zapiske", "Odpri novo okno", "Pokaži vreme", "Od prijatelja belo vino" })
    Check($"not torn apart \"{other}\"", Say(other).Os.Last is not ("key new_tab" or "launch Notepad") && Say(other).Decision.OverlayChange != OverlayRequest.ShowNumbers, Say(other).Os.Last);

// Everything listed under "What you can say" must work in both languages.
foreach (var c in CommandCatalog.All)
    foreach (string say in new[] { c.English, c.Slovenian })
        Check($"catalog \"{say}\"", Say(say).Decision.Handled, Say(say).Decision.StatusFeedback);

Check("news is not a new tab", Say("Odpri novice").Os.Last != "key new_tab");

var (numbers, _, _) = Say("Pokaži številke");
Equal("numbers overlay", OverlayRequest.ShowNumbers, numbers.OverlayChange);
{
    var (_, os, brain) = Say("nothing");
    brain.IsNumbersOverlayVisible = true;
    brain.ProcessUtterance("sedem", ListeningState.Listening, new AppConfig(), new FocusContextInfo());
    Equal("Slovenian number clicks badge", "badge 7", os.Last);
    brain.IsNumbersOverlayVisible = true;
    brain.ProcessUtterance("Twenty three.", ListeningState.Listening, new AppConfig(), new FocusContextInfo());
    Equal("two-digit number clicks badge", "badge 23", os.Last);
}

// Text fields: speech is typed, clear commands still run
Equal("dictation is typed", "type I will be there at five ", Say("I will be there at five", textField: true).Os.Last);
Equal("slovenian dictation is typed", "type Pridem ob petih ", Say("Pridem ob petih", textField: true).Os.Last);
Equal("command in a text field", "close-tabs 1", Say("Close tab", textField: true).Os.Last);
Equal("sentence with a command word is typed", true, Say("We should open the discussion with a question", textField: true).Os.Last.StartsWith("type "));

// Wake and sleep
foreach (string wake in new[] { "Hey Pilot.", "Zbudi se.", "Zbudise", "Wake up!", "Hey, pilot" })
    Equal($"wakes on \"{wake}\"", ListeningState.Listening, Say(wake, state: ListeningState.Standby).Decision.NewListeningState);
Equal("wake phrase with command", "launch Google Chrome", Say("Hey Pilot, open Chrome.", state: ListeningState.Standby).Os.Last);
Equal("slovenian wake with command", "launch Google Chrome", Say("Zbudi se in odpri Chrome", state: ListeningState.Standby).Os.Last);
foreach (string talk in new[] { "I told the pilot about it", "Kaj bomo danes kuhali", "Open Chrome" })
    Equal($"stays asleep on \"{talk}\"", "StandbyIgnored", Say(talk, state: ListeningState.Standby).Decision.ActionCategory);
Equal("go to sleep", ListeningState.Standby, Say("Go to sleep").Decision.NewListeningState);
Equal("pojdi spat", ListeningState.Standby, Say("Pojdi spat.").Decision.NewListeningState);

// Chains
{
    var d = Say("Open Chrome and then search for cats").Decision;
    Check("chain keeps the next step", d.FollowUpUtterances is ["search for cats"], string.Join("|", d.FollowUpUtterances ?? []));
    Equal("open and write waits for the window", "type-next Buy milk ", Say("Open Notepad and write buy milk").Os.Last);
}

// ---------------------------------------------------------------- Speech detection
short[] Frame(double amplitude, int seed)
{
    var random = new Random(seed);
    return Enumerable.Range(0, SpeechSegmenter.SamplesPerFrame).Select(_ => (short)((random.NextDouble() * 2 - 1) * amplitude * 32767 * 1.73)).ToArray();
}
List<SpeechPhrase> Hear(SpeechSegmenter s, params (double Level, int Ms)[] sound)
{
    var heard = new List<SpeechPhrase>();
    void Add(SpeechPhrase p) => heard.Add(p);
    s.PhraseCompleted += Add;
    int i = 0;
    foreach (var (level, ms) in sound)
        for (int t = 0; t < ms; t += SpeechSegmenter.FrameMs)
        {
            var f = Frame(level, i++);
            s.Push(f, SpeechSegmenter.Rms(f));
        }
    s.PhraseCompleted -= Add;
    return heard;
}
{
    var one = Hear(new SpeechSegmenter(), (0.002, 1000), (0.08, 900), (0.002, 900));
    Equal("one phrase", 1, one.Count);
    Check("keeps the start of the phrase", one.Count == 1 && one[0].DurationMs is >= 1300 and <= 1800, one.Count == 1 ? $"{one[0].DurationMs} ms" : "");
    Equal("two phrases", 2, Hear(new SpeechSegmenter(), (0.002, 1000), (0.08, 700), (0.002, 900), (0.08, 700), (0.002, 900)).Count);
    Equal("a click is not speech", 0, Hear(new SpeechSegmenter(), (0.002, 1000), (0.3, 50), (0.002, 900), (0.3, 50), (0.002, 900)).Count);
    Equal("a knock is not speech", 0, Hear(new SpeechSegmenter(), (0.002, 1000), (0.3, 100), (0.002, 1000)).Count);
    // A fan that got louder settles into the background instead of becoming an endless phrase.
    var fan = new SpeechSegmenter();
    Hear(fan, (0.012, 20000));
    Equal("steady fan noise is ignored", 0, Hear(fan, (0.012, 5000)).Count);
    Equal("speech over the fan is heard", 1, Hear(fan, (0.09, 900), (0.012, 1200)).Count);
    Check("long talk is cut at 15 s", Hear(new SpeechSegmenter(), (0.002, 500), (0.1, 16000), (0.002, 900))[0].DurationMs <= 15000);

    var early = new SpeechSegmenter { OpeningMs = 2600 };
    int openings = 0;
    early.PhraseOpening += p => { openings++; Check("opening length", p.DurationMs is >= 2500 and <= 2800, $"{p.DurationMs}"); };
    Hear(early, (0.002, 1000), (0.08, 6000), (0.002, 900));
    Equal("one opening per phrase", 1, openings);
    Hear(early, (0.08, 900), (0.002, 900));
    Equal("short phrase has no opening", 1, openings);

    var held = new SpeechSegmenter();
    var flushed = new List<SpeechPhrase>();
    held.PhraseCompleted += flushed.Add;
    Hear(held, (0.002, 500), (0.08, 800));
    held.Flush();
    Equal("releasing the key ends the phrase", 1, flushed.Count);
}

// ---------------------------------------------------------------- Command after the wake phrase
{
    // 1 s of wake phrase, 300 ms pause, 600 ms of command, 500 ms of silence
    var loud = (int ms) => Enumerable.Range(0, ms * 16).Select(i => (short)(8000 * Math.Sin(i * 0.3)));
    var quiet = (int ms) => Enumerable.Repeat((short)20, ms * 16);
    var phrase = new SpeechPhrase([.. loud(1000), .. quiet(300), .. loud(600), .. quiet(500)], 1600, 800, 0.02);
    Equal("command after the wake phrase", 600, phrase.After(1100).VoicedMs);
    Equal("nothing after the wake phrase", 0, phrase.After(1950).VoicedMs);
    Equal("past the end", 0, phrase.After(99000).Samples.Length);
}
// A cut that came a little early leaves the wake phrase in the text. It must not end up in the command.
Equal("leftover wake phrase", "launch Google Chrome", Say("Zbudi se, odpri Chrome.").Os.Last);
Equal("leftover wake phrase in English", "launch Google Chrome", Say("Hey Pilot, open Chrome.").Os.Last);

// ---------------------------------------------------------------- Wake gate
{
    SpeechPhrase P(int ms, int quiet = 2000, int voiced = -1) => new(new short[ms * 16], voiced < 0 ? ms - 400 : voiced, quiet);
    var gate = new WakeGate { ChecksPerMinute = 6 };
    Check("checks a short phrase", gate.ShouldCheck(P(1400), 0));
    Check("ignores a blip", !gate.ShouldCheck(P(600, voiced: 150), 0));
    Check("ignores running talk", !gate.ShouldCheck(P(2600, quiet: 100), 0));
    int spent = Enumerable.Range(0, 60).Count(i => gate.ShouldCheck(P(2600), i * 1000));
    Check("a minute of television stays within budget", spent <= 9, $"{spent} checks");
    Check("still hears a short phrase afterwards", gate.ShouldCheck(P(1300), 60000));
    Equal("opening is trimmed", WakeGate.OpeningMs * 16, WakeGate.Opening(P(9000)).Length);
}

// ---------------------------------------------------------------- Power plan
{
    var office = PowerPlan.For(new MachineState(32000, 16, false, false, false, 100));
    var notebook = PowerPlan.For(new MachineState(16000, 8, true, true, false, 70));
    var low = PowerPlan.For(new MachineState(4000, 4, true, true, false, 15));
    Equal("desktop runs at full speed", PowerTier.Full, office.Tier);
    Equal("battery saves", PowerTier.Balanced, notebook.Tier);
    Equal("low battery saves more", PowerTier.Saver, low.Tier);
    Check("fewer threads on battery", notebook.RecognitionThreads < PowerPlan.For(new MachineState(16000, 8, true, false, false, 70)).RecognitionThreads);
    Check("no heavy voice on 4 GB", !low.UseNeuralVoice);
    Equal("can be switched off", PowerTier.Full, PowerPlan.For(new MachineState(16000, 8, true, true, true, 5), adaptToPower: false).Tier);
    foreach (int cores in new[] { 1, 2, 4, 8, 32 })
        Check($"threads fit {cores} cores", PowerPlan.For(new MachineState(8000, cores, false, false, false, 100)).RecognitionThreads is var t && t >= 1 && t <= Math.Max(1, cores), $"{t}");
    Equal("tiny only for English on weak machines", "whisper-base", PowerPlan.RecommendedModel(new MachineState(4000, 2, true, true, false, 50), englishOnly: false));
    Check("parakeet not offered on 8 GB", !PowerPlan.CanRunParakeet(new MachineState(8000, 8, true, false, false, 50)));
}

// ---------------------------------------------------------------- Microphones
{
    MicrophoneDevice[] devices = [new(0, "Headset (WH-1000XM4 Hands-Free "), new(1, "Microphone Array (Realtek(R) Au"), new(2, "USB Microphone (Blue Yeti)")];
    Equal("system default", -1, MicrophonePicker.Pick(devices, "", "USB Microphone (Blue Yeti)", true));
    Equal("built-in instead of Bluetooth", 1, MicrophonePicker.Pick(devices, "", devices[0].Name, true));
    Equal("Bluetooth when allowed", -1, MicrophonePicker.Pick(devices, "", devices[0].Name, false));
    Equal("chosen device by full name", 1, MicrophonePicker.Pick(devices, "Microphone Array (Realtek(R) Audio)", null, true));
    Equal("unplugged device falls back", -1, MicrophonePicker.Pick(devices, "Dock microphone", "USB Microphone (Blue Yeti)", true));
}

// ---------------------------------------------------------------- Shortcuts and position
{
    Check("parses Ctrl+Shift+Space", HotkeySpec.TryParse("Ctrl+Shift+Space", out var k) && k.Modifiers == 6 && k.VirtualKey == 0x20);
    Check("all presets parse", HotkeySpec.Presets.All(p => HotkeySpec.TryParse(p, out _)));
    Check("rejects a bare key", !HotkeySpec.TryParse("A", out _));
    Check("rejects nonsense", !HotkeySpec.TryParse("Ctrl+Foo", out _) && !HotkeySpec.TryParse("", out _) && !HotkeySpec.TryParse("Ctrl+A+B", out _));

    var full = new PixelRect(0, 0, 1920, 1032);
    var small = new PixelRect(0, 0, 1366, 720);
    var left = new PixelRect(-2560, -300, 2560, 1400);
    foreach (var screen in new[] { full, small, left })
        foreach (var edge in new[] { PillEdge.Top, PillEdge.Bottom })
            foreach (double along in new[] { -1, 0, 0.37, 0.5, 1, 7, double.NaN })
            {
                var (x, y) = new PillAnchor(edge, along).Place(screen, 540, 176, 1);
                Check($"pill on screen {screen.Width} {edge} {along}", x >= screen.Left && x + 540 <= screen.Right && y >= screen.Top && y + 176 <= screen.Bottom, $"{x},{y}");
            }
    Equal("drop near the middle snaps to it", new PillAnchor(PillEdge.Top, 0.5), PillAnchor.FromDrop(full, new PixelRect(700, 40, 540, 176)));
    Equal("drop at the bottom right", new PillAnchor(PillEdge.Bottom, 1), PillAnchor.FromDrop(full, new PixelRect(1370, 840, 540, 176)));
}

// ---------------------------------------------------------------- Settings
{
    string old = """
    { "ModelId": "windows-sapi", "EcoMode": true, "Language": "auto", "LastDetectedLanguage": "sl", "InputDeviceId": 2, "AutoLanguages": ["sl"],
      "ContextMode": "Auto", "ThemeMode": "GlassDark", "CompactPillMode": true, "ActiveVoiceId": "nova", "SilenceHoldMs": 680, "ConfigVersion": 5,
      "WakePhrases": ["wake up", "voice access", "moj računalnik"], "AppNicknames": { "Shortcut:Word": "pisarna" },
      "CustomMacros": [ { "Id": "x", "Phrase": "start work", "ActionType": "OpenUrl", "Target": "https://example.com", "SpokenReply": "", "Enabled": true } ] }
    """;
    string path = Path.Combine(data, "settings.json");
    File.WriteAllText(path, old);
    var c = AppConfig.Load(path);
    Equal("removed engine is replaced", "whisper-base", c.ModelId);
    Equal("theme migrated", "Dark", c.ThemeMode);
    Equal("voice migrated", "heart", c.ActiveVoiceId);
    Equal("starts with the wake phrase", ListenMode.WakePhrase, c.ListenMode);
    Equal("nicknames kept", "pisarna", c.AppNicknames["Shortcut:Word"]);
    Equal("macros kept", "start work", c.CustomMacros.Single().Phrase);
    Check("own wake phrase kept, risky one gone", c.WakePhrases.Contains("moj računalnik") && c.WakePhrases.Contains("hey pilot") && !c.WakePhrases.Contains("voice access"));
    Check("online voices are off", !c.OnlineVoices && !c.KeepRecognitionLog);
    Equal("saved in the new format", AppConfig.CurrentVersion, AppConfig.Load(path).ConfigVersion);

    File.WriteAllText(path, "{ broken");
    Equal("broken settings start fresh", "whisper-base", AppConfig.Load(path).ModelId);
    Check("broken settings are kept aside", File.Exists(path + ".broken"));
}

// ---------------------------------------------------------------- Language helpers and translations
{
    Equal("sl by letters", "sl", SpeechText.GuessEnglishOrSlovenian("Zapri vse zavihke č"));
    Equal("sl by words", "sl", SpeechText.GuessEnglishOrSlovenian("odpri nov zavihek"));
    Equal("en by words", "en", SpeechText.GuessEnglishOrSlovenian("open a new tab"));
    Equal("unknown stays unknown", null, SpeechText.GuessEnglishOrSlovenian("Spotify"));
    Equal("status translated", "Odprto: Google Chrome", UiText.Status("Opened Google Chrome", "sl"));
    Equal("nested status translated", "Odprto: Notepad, nato tipkam", UiText.Status("Opened Notepad, then typing", "sl"));
    Equal("english stays english", "Opened Google Chrome", UiText.Status("Opened Google Chrome", "en"));

    string root = AppContext.BaseDirectory;
    while (!Directory.Exists(Path.Combine(root, "desktop"))) root = Path.GetDirectoryName(root)!;
    var keys = new HashSet<string>();
    foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "desktop"), "*.*", SearchOption.AllDirectories))
    {
        if (file.Contains("/obj/") || file.Contains("\\obj\\")) continue;
        string source = file.EndsWith(".xaml") || file.EndsWith(".cs") ? File.ReadAllText(file) : "";
        foreach (Match m in Regex.Matches(source, @"\{v:T '([^']*)'\}|UiText\.T\(""((?:[^""\\]|\\.)*)""\)|Show\(AssistantPhase\.\w+, (?:message: )?""([^""]+)""|message: ""([^""]+)"""))
            keys.Add(Regex.Unescape(m.Groups.Values.Skip(1).First(g => g.Success).Value));
    }
    foreach (var c in CommandCatalog.All) { keys.Add(c.Group); keys.Add(c.Does); }
    foreach (string key in keys) Check($"Slovenian text for \"{key}\"", UiText.TranslatedKeys.Contains(key));
    Check("found the interface texts", keys.Count > 150, $"{keys.Count}");
    // Same placeholders on both sides, or string.Format would throw at run time.
    foreach (string key in UiText.TranslatedKeys)
        Check($"placeholders of \"{key}\"", Places(key).SetEquals(Places(UiText.T(key, "sl"))), UiText.T(key, "sl"));
}
static HashSet<string> Places(string s) => Regex.Matches(s, @"\{(\d)").Select(m => m.Groups[1].Value).ToHashSet();

// ---------------------------------------------------------------- Assistant skills
{
    Check("battery answer", Say("How much battery do I have").Decision.TalkbackText.Contains("64%"));
    Check("battery answer in Slovenian", Say("Koliko je baterije").Decision.TalkbackText.Contains("64 odstotkih"), Say("Koliko je baterije").Decision.TalkbackText);
    Check("maths", Say("What is 15 percent of 80").Decision.TalkbackText.Contains("12"), Say("What is 15 percent of 80").Decision.TalkbackText);

    string dir = Directory.CreateTempSubdirectory("voxpilot-timer").FullName;
    using var skills = new AssistantSkills(dir, () => new BatteryInfo(false, 0, true, 0));
    using var rang = new ManualResetEventSlim();
    skills.Announce += (_, _, urgent) => { if (urgent) rang.Set(); };
    skills.TryHandle("Set a timer for 1 second", "set a timer for 1 second", new AppConfig(), false);
    Equal("timer is pending", 1, skills.Pending.Count);
    Check("timer rings without a running clock", rang.Wait(4000));
}

Directory.Delete(data, recursive: true);
Console.WriteLine($"{passed} passed, {failures.Count} failed");
foreach (string f in failures) Console.WriteLine("FAIL  " + f);
return failures.Count == 0 ? 0 : 1;
