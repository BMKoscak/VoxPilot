using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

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

    [JsonIgnore]
    public System.Windows.Media.ImageSource? IconImage { get; set; }
}

public class AppConfig
{
    public string ModelId { get; set; } = "whisper-base";
    public bool EcoMode { get; set; } = false;
    public string Language { get; set; } = "auto";
    public string LastDetectedLanguage { get; set; } = "en";
    public int InputDeviceId { get; set; } = -1; // -1 = Default System Microphone
    public bool TranslateToEnglish { get; set; } = false;

    /// <summary>
    /// Languages Whisper may pick from when Language = "auto". Restricting detection to the languages
    /// the user actually speaks stops short commands being misheard as Croatian, Russian, etc.
    /// </summary>
    public List<string> AutoLanguages { get; set; } = DefaultAutoLanguages();

    public static List<string> DefaultAutoLanguages()
    {
        // Always keep English and Slovenian available. An English Windows install used to lock
        // auto-detect to English only, so Slovenian commands were rewritten as nonsense.
        var list = new List<string> { "sl", "en" };
        string sys = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        string sysRegion = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant();
        if (sys.Length == 2 && !list.Contains(sys)) list.Insert(0, sys);
        if (sysRegion == "si" && !list.Contains("sl")) list.Insert(0, "sl");
        return list;
    }

    [JsonIgnore]
    public List<string> EffectiveAutoLanguages
    {
        get
        {
            var set = new List<string>();
            foreach (var l in AutoLanguages ?? new List<string>())
            {
                string c = (l ?? "").Trim().ToLowerInvariant();
                if (c.Length >= 2 && !set.Contains(c)) set.Add(c);
            }
            if (!string.IsNullOrWhiteSpace(LastDetectedLanguage) && !set.Contains(LastDetectedLanguage) && set.Count < 2)
                set.Add(LastDetectedLanguage);
            if (set.Count == 0) set.Add("en");
            return set;
        }
    }

    [JsonIgnore]
    public string EffectiveUiLanguage => (string.IsNullOrWhiteSpace(Language) || Language == "auto")
        ? (string.IsNullOrWhiteSpace(LastDetectedLanguage) ? "en" : LastDetectedLanguage)
        : Language;
    public ContextMode ContextMode { get; set; } = ContextMode.Auto;
    public string ThemeMode { get; set; } = "SystemAuto"; // "SystemAuto" | "GlassDark" | "FrostedLight"
    public bool DockReserveWorkArea { get; set; } = true;
    public bool CompactPillMode { get; set; } = false;
    public bool TalkbackEnabled { get; set; } = true;
    public string ActiveVoiceId { get; set; } = "heart";
    public double VadThreshold { get; set; } = 0.015;
    public int SilenceHoldMs { get; set; } = 520;
    public int ConfigVersion { get; set; } = 5;
    public bool AutoCapitalizeDictation { get; set; } = true;

    /// <summary>City used for "what's the weather" when no city is named. Set by voice: "my city is Maribor".</summary>
    public string AssistantHomeCity { get; set; } = "";

    public List<string> WakePhrases { get; set; } = new()
    {
        "wake up", "hey pilot", "voice access", "start listening", "resume listening",
        "zbudi se", "aufwachen", "despierta", "réveille-toi"
    };

    public List<string> StandbyPhrases { get; set; } = new()
    {
        "go to sleep", "standby", "standby mode", "sleep mode", "stop listening", "pause listening",
        "pojdi spat", "ruhemodus", "modo espera"
    };

    public Dictionary<string, string> AppNicknames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<VoicePersona> CustomVoices { get; set; } = new();

    public List<VoiceMacro> CustomMacros { get; set; } = new()
    {
        new VoiceMacro
        {
            Id = "m1",
            Phrase = "workspace notes",
            ActionType = "LaunchApp",
            Target = "notepad.exe",
            SpokenReply = "Here's Notepad for you."
        },
        new VoiceMacro
        {
            Id = "m2",
            Phrase = "system monitor",
            ActionType = "LaunchApp",
            Target = "taskmgr.exe",
            SpokenReply = "Opening Task Manager."
        }
    };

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
        try
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts);
                if (cfg != null)
                {
                    // Migrate legacy default "nova" SAPI ID to lifelike human "heart" voice
                    if (cfg.ActiveVoiceId == "nova") cfg.ActiveVoiceId = "heart";

                    // v3 migration: old configs (no ConfigVersion in JSON → 0) get the faster end-of-speech
                    // cutoff and an auto-language list.
                    if (!json.Contains("\"ConfigVersion\""))
                    {
                        if (cfg.SilenceHoldMs == 680) cfg.SilenceHoldMs = 520;
                        if (cfg.AutoLanguages == null || cfg.AutoLanguages.Count == 0) cfg.AutoLanguages = DefaultAutoLanguages();
                        cfg.ConfigVersion = 3;
                        cfg.Save(filePath);
                    }

                    // v4: Whisper Tiny barely understands Slovenian (most "it didn't get my command" reports).
                    // Move Slovenian speakers to Base once; they can still pick Tiny again in Control Studio.
                    if (cfg.ConfigVersion < 4)
                    {
                        bool speaksSlovenian = cfg.Language == "sl" ||
                                               (cfg.AutoLanguages ?? new List<string>()).Contains("sl") ||
                                               cfg.LastDetectedLanguage == "sl";
                        if (speaksSlovenian && cfg.ModelId == "whisper-tiny") cfg.ModelId = "whisper-base";
                        if (cfg.SilenceHoldMs == 680) cfg.SilenceHoldMs = 520;
                        if (cfg.WakePhrases != null && !cfg.WakePhrases.Any(p => string.Equals(p, "zbudi se", StringComparison.OrdinalIgnoreCase)))
                            cfg.WakePhrases.Add("zbudi se");
                        cfg.ConfigVersion = 4;
                        cfg.Save(filePath);
                    }

                    // v5: English Windows locked auto-detect to English, so Slovenian never ran.
                    // Keep both languages available, prefer the more accurate Base model, and stop
                    // pinning the recognizer to two CPU threads on a regular laptop.
                    if (cfg.ConfigVersion < 5)
                    {
                        cfg.AutoLanguages ??= new List<string>();
                        if (!cfg.AutoLanguages.Contains("en")) cfg.AutoLanguages.Add("en");
                        if (!cfg.AutoLanguages.Contains("sl")) cfg.AutoLanguages.Insert(0, "sl");
                        if (cfg.ModelId == "whisper-tiny") cfg.ModelId = "whisper-base";
                        cfg.EcoMode = false;
                        cfg.ConfigVersion = 5;
                        cfg.Save(filePath);
                    }
                    return cfg;
                }
            }
        }
        catch { }

        var fresh = new AppConfig();
        fresh.Save(filePath);
        return fresh;
    }

    public void Save(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { }
    }
}
