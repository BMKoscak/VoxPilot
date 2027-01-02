using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoxPilot.Core;

namespace VoxPilot.Models;

public enum ListeningState
{
    Off,
    Standby,
    Listening
}

public enum ContextMode
{
    Auto,
    CommandOnly,
    DictationOnly
}

/// <summary>When the microphone is open.</summary>
public enum ListenMode
{
    /// <summary>Sleeps until it hears the wake phrase, then listens for a few seconds.</summary>
    WakePhrase,
    /// <summary>The microphone is closed until the shortcut is tapped or held.</summary>
    PushToTalk,
    /// <summary>Acts on everything it hears.</summary>
    Always
}

public class VoicePersona
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Heart — Warm & Natural";
    public string Subtitle { get; set; } = "Real Human Neural Voice • US Female";
    public bool BuiltIn { get; set; }
    public string Engine { get; set; } = "kokoro"; // "kokoro" (Real Human Neural) | "sapi-dsp" (Ultra-Light Fallback)
    public string KokoroVoiceId { get; set; } = "af_heart";
    public string SystemVoiceName { get; set; } = "";
    public double PitchSemitones { get; set; } = 0.0;
    public double Speed { get; set; } = 1.03;
    public int Volume { get; set; } = 95;
    public double BassDb { get; set; } = 0.0;
    public double TrebleDb { get; set; } = 0.0;
    public double RoboticMix { get; set; } = 0.0;
    public string Style { get; set; } = "natural";
    public string PrefixPhrase { get; set; } = "";
    public string CustomClipPath { get; set; } = "";
    public bool UseCustomClip { get; set; }
}

public class VoiceMacro
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Phrase { get; set; } = "";
    public string ActionType { get; set; } = "LaunchApp";
    public string Target { get; set; } = "";
    public string SpokenReply { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public class DiscoveredApp
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string LaunchTarget { get; set; } = "";
    public string LaunchKind { get; set; } = "Shortcut";
    public string IconSourcePath { get; set; } = "";
    public string CustomNicknames { get; set; } = "";

    /// <summary>A WPF ImageSource, kept untyped so the model stays free of UI references.</summary>
    [JsonIgnore]
    public object? IconImage { get; set; }
}

public class AppConfig
{
    public const int CurrentVersion = 6;

    public int ConfigVersion { get; set; } = CurrentVersion;
    public bool SetupCompleted { get; set; }

    // ---- Listening
    public ListenMode ListenMode { get; set; } = ListenMode.WakePhrase;
    /// <summary>Seconds to stay awake after the last command. 0 = follow the power plan.</summary>
    public int AwakeSeconds { get; set; }
    public double VadThreshold { get; set; } = 0.015;
    public int SilenceHoldMs { get; set; } = 520;
    /// <summary>Chosen microphone by name; empty = automatic.</summary>
    public string MicrophoneName { get; set; } = "";
    /// <summary>In automatic mode, use the laptop's own microphone instead of a Bluetooth headset's.</summary>
    public bool AvoidBluetoothMic { get; set; } = true;
    public string ListenHotkey { get; set; } = "Ctrl+Shift+Space";
    public string DictationHotkey { get; set; } = "Alt+Shift+Space";
    public string NumbersHotkey { get; set; } = "Ctrl+Shift+G";

    // ---- Languages
    /// <summary>"auto" or a language code.</summary>
    public string Language { get; set; } = "auto";
    public string LastDetectedLanguage { get; set; } = "en";
    /// <summary>
    /// Languages speech may be detected as when Language is "auto". A short list keeps short commands from being
    /// misheard as Croatian, Russian and so on.
    /// </summary>
    public List<string> AutoLanguages { get; set; } = DefaultAutoLanguages();
    /// <summary>Language of the interface: "auto" follows Windows.</summary>
    public string UiLanguage { get; set; } = "auto";
    public bool TranslateToEnglish { get; set; }

    // ---- Speech model and power
    public string ModelId { get; set; } = "whisper-base";
    /// <summary>Use fewer threads, fewer wake checks and no animation on battery.</summary>
    public bool AdaptToPower { get; set; } = true;
    /// <summary>Keep a local text log of recognised phrases for troubleshooting. Off: nothing you say is stored.</summary>
    public bool KeepRecognitionLog { get; set; }

    // ---- Behaviour
    public ContextMode ContextMode { get; set; } = ContextMode.Auto;
    public bool AutoCapitalizeDictation { get; set; } = true;
    /// <summary>City used for "what's the weather" when no city is named. Set by voice: "my city is Maribor".</summary>
    public string AssistantHomeCity { get; set; } = "";

    // ---- Voice replies
    public bool TalkbackEnabled { get; set; } = true;
    public string ActiveVoiceId { get; set; } = "heart";
    /// <summary>Lets replies in languages without a good offline voice use Microsoft's online voices.</summary>
    public bool OnlineVoices { get; set; }

    // ---- Look
    /// <summary>"System", "Light" or "Dark".</summary>
    public string ThemeMode { get; set; } = "System";
    public PillEdge PillEdge { get; set; } = PillEdge.Top;
    public double PillAlong { get; set; } = 0.5;
    /// <summary>Display the pill was last placed on. Falls back to the main display when it is unplugged.</summary>
    public string PillScreen { get; set; } = "";
    public bool HideInFullScreen { get; set; } = true;

    public List<string> WakePhrases { get; set; } = ["hey pilot", "zbudi se"];

    public List<string> StandbyPhrases { get; set; } =
        ["go to sleep", "standby", "stop listening", "pojdi spat", "nehaj poslušati"];

    public Dictionary<string, string> AppNicknames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<VoicePersona> CustomVoices { get; set; } = [];
    public List<VoiceMacro> CustomMacros { get; set; } =
    [
        new VoiceMacro { Id = "m1", Phrase = "workspace notes", ActionType = "LaunchApp", Target = "notepad.exe", SpokenReply = "Here's Notepad for you." },
        new VoiceMacro { Id = "m2", Phrase = "system monitor", ActionType = "LaunchApp", Target = "taskmgr.exe", SpokenReply = "Opening Task Manager." },
    ];

    /// <summary>English plus the languages this PC is set up for (display language, formats and region).</summary>
    public static List<string> DefaultAutoLanguages()
    {
        var list = new List<string>();
        void Add(string? code)
        {
            code = (code ?? "").ToLowerInvariant();
            if (code.Length == 2 && code != "iv" && !list.Contains(code)) list.Add(code);
        }
        try
        {
            Add(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            Add(CultureInfo.CurrentCulture.TwoLetterISOLanguageName);
            if (RegionInfo.CurrentRegion.TwoLetterISORegionName.Equals("SI", StringComparison.OrdinalIgnoreCase)) Add("sl");
        }
        catch (CultureNotFoundException) { }
        Add("en");
        return list;
    }

    [JsonIgnore]
    public List<string> EffectiveAutoLanguages
    {
        get
        {
            var set = (AutoLanguages ?? []).Select(l => (l ?? "").Trim().ToLowerInvariant()).Where(l => l.Length >= 2).Distinct().ToList();
            if (set.Count == 0) set.Add("en");
            return set;
        }
    }

    /// <summary>Language of labels and messages on screen.</summary>
    [JsonIgnore]
    public string EffectiveUiLanguage
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(UiLanguage) && UiLanguage != "auto") return UiLanguage;
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        }
    }

    /// <summary>Language replies are spoken in: the one you last spoke.</summary>
    [JsonIgnore]
    public string ReplyLanguage => string.IsNullOrWhiteSpace(Language) || Language == "auto"
        ? (string.IsNullOrWhiteSpace(LastDetectedLanguage) ? "en" : LastDetectedLanguage)
        : Language;

    public static List<VoicePersona> GetBuiltInVoices() => new()
    {
        new VoicePersona
        {
            Id = "heart", Name = "Heart — Warm & Expressive", Subtitle = "Kokoro Human Voice • US Woman",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "af_heart", Speed = 1.03, Volume = 96
        },
        new VoicePersona
        {
            Id = "michael", Name = "Michael — Friendly & Grounded", Subtitle = "Kokoro Human Voice • US Man",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "am_michael", Speed = 1.02, Volume = 96
        },
        new VoicePersona
        {
            Id = "bella", Name = "Bella — Smooth Conversational", Subtitle = "Kokoro Human Voice • US Woman",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "af_bella", Speed = 1.04, Volume = 95
        },
        new VoicePersona
        {
            Id = "liam", Name = "Liam — Clear & Modern", Subtitle = "Kokoro Human Voice • US Man",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "am_liam", Speed = 1.04, Volume = 95
        },
        new VoicePersona
        {
            Id = "nicole", Name = "Nicole — Calm & Soft-Spoken", Subtitle = "Kokoro Human Voice • US Woman",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "af_nicole", Speed = 1.00, Volume = 94
        },
        new VoicePersona
        {
            Id = "emma", Name = "Emma — Articulate British", Subtitle = "Kokoro Human Voice • UK Woman",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "bf_emma", Speed = 1.02, Volume = 95
        },
        new VoicePersona
        {
            Id = "george", Name = "George — Refined British", Subtitle = "Kokoro Human Voice • UK Man",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "bm_george", Speed = 1.01, Volume = 96
        },
        new VoicePersona
        {
            Id = "puck", Name = "Puck — Upbeat & Dynamic", Subtitle = "Kokoro Human Voice • US Man",
            BuiltIn = true, Engine = "kokoro", KokoroVoiceId = "am_puck", Speed = 1.06, Volume = 95
        }
    };

    public List<VoicePersona> GetAllVoices()
    {
        var all = GetBuiltInVoices();
        if (CustomVoices != null) all.AddRange(CustomVoices);
        return all;
    }

    public VoicePersona GetActiveVoice()
    {
        var all = GetAllVoices();
        return all.Find(v => string.Equals(v.Id, ActiveVoiceId, StringComparison.OrdinalIgnoreCase)) ?? all[0];
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AppConfig Load(string filePath)
    {
        if (File.Exists(filePath))
        {
            try
            {
                string json = File.ReadAllText(filePath);
                var cfg = Parse(json);
                if (cfg != null)
                {
                    if (cfg.ConfigVersion != CurrentVersion || !json.Contains("\"ConfigVersion\""))
                    {
                        Migrate(cfg, json);
                        cfg.Save(filePath);
                    }
                    return cfg;
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Keep the unreadable file so nicknames and macros can be rescued, and start with defaults.
                try { File.Copy(filePath, filePath + ".broken", overwrite: true); } catch (IOException) { }
            }
        }

        var fresh = new AppConfig();
        fresh.Save(filePath);
        return fresh;
    }

    public static AppConfig? Parse(string json) => JsonSerializer.Deserialize<AppConfig>(json, JsonOpts);

    /// <summary>Brings settings from VoxPilot 2.x and 3.x up to date. Nicknames, macros and voices are kept.</summary>
    public static void Migrate(AppConfig cfg, string json)
    {
        if (cfg.ActiveVoiceId == "nova") cfg.ActiveVoiceId = "heart";
        if (cfg.SilenceHoldMs == 680) cfg.SilenceHoldMs = 520;
        // The Windows SAPI recogniser is gone: it has no Slovenian and barely understood English commands.
        if (cfg.ModelId is not ("whisper-tiny" or "whisper-base" or "whisper-small" or "parakeet-v3")) cfg.ModelId = "whisper-base";
        cfg.ThemeMode = cfg.ThemeMode switch { "GlassDark" or "Dark" => "Dark", "FrostedLight" or "Light" => "Light", _ => "System" };
        cfg.WakePhrases ??= [];
        foreach (string p in new[] { "hey pilot", "zbudi se" })
            if (!cfg.WakePhrases.Contains(p, StringComparer.OrdinalIgnoreCase)) cfg.WakePhrases.Add(p);
        // Everyday phrases that woke earlier versions by accident.
        cfg.WakePhrases.RemoveAll(p => p is "voice access" or "start listening" or "resume listening");
        cfg.AutoLanguages ??= DefaultAutoLanguages();
        if (!cfg.AutoLanguages.Contains("en")) cfg.AutoLanguages.Add("en");
        cfg.ConfigVersion = CurrentVersion;
    }

    private static readonly Lock SaveLock = new();

    public void Save(string filePath)
    {
        // Written next to the old file and swapped in, so a battery that dies mid-write cannot corrupt the settings.
        try
        {
            lock (SaveLock)
            {
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = filePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
                File.Move(tmp, filePath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
