using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using VoxPilot.Models;
using VoxPilot.Services;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace VoxPilot.Views;

public partial class TopVoiceBarWindow : Window
{
    private readonly string _projectRoot;
    private readonly string _configPath;
    public AppConfig Config { get; private set; }
    public NativeOsController OsController { get; }
    public AudioCaptureAndDspService AudioService { get; }
    public LocalWhisperClient WhisperClient { get; }
    public SmartVoiceBrain Brain { get; }
    public ThemePalette CurrentPalette { get; private set; }

    private readonly ScreenOverlayWindow _overlayWindow;
    private ControlStudioWindow? _studioWindow;
    private NotifyIcon? _trayIcon;
    private IntPtr _hwnd;

    public ListeningState CurrentState { get; private set; } = ListeningState.Listening;
    private FocusContextInfo _latestFocus = new();
    private double _smoothedRms;
    private double _animLevel;
    private volatile bool _isTranscribing;
    private bool _exiting;
    private readonly SemaphoreSlim _transcribeGate = new(1, 1);
    private int _queuedUtterances;
    private string _pendingDetectedLanguage = "";
    private bool _speechReady;
    private bool _helpOpen;

    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    public event Action<string, string, int>? OnActivityLogged;
    public event Action<ThemePalette>? OnThemeChanged;

    public TopVoiceBarWindow()
    {
        InitializeComponent();

        _projectRoot = ResolveProjectRoot();
        _configPath = Path.Combine(_projectRoot, "data", "desktop_config.json");
        RecognitionLog.Init(Path.Combine(_projectRoot, "data"));
        Config = AppConfig.Load(_configPath);
        CurrentPalette = WindowsThemeAndGlassService.BuildPalette(Config.ThemeMode);

        OsController = new NativeOsController();
        AudioService = new AudioCaptureAndDspService
        {
            VadThreshold = Config.VadThreshold,
            SilenceHoldMs = Config.SilenceHoldMs,
            SelectedDeviceId = Config.InputDeviceId
        };
        WhisperClient = new LocalWhisperClient(_projectRoot);
        Brain = new SmartVoiceBrain(OsController, Path.Combine(_projectRoot, "data"));
        Brain.Skills.Announce += OnAssistantAnnounce;
        _overlayWindow = new ScreenOverlayWindow(OsController);

        SourceInitialized += OnBarSourceInitialized;
        Loaded += OnBarLoaded;
        Closing += OnBarClosing;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
    }

    private static string ResolveProjectRoot()
    {
        string baseDir = AppContext.BaseDirectory;
        var dir = new DirectoryInfo(baseDir);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "package.json")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return baseDir;
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(RefreshVisualTheme);
    }

    public void RefreshVisualTheme()
    {
        CurrentPalette = WindowsThemeAndGlassService.BuildPalette(Config.ThemeMode);
        WindowsThemeAndGlassService.ApplyAcrylicBlur(this, CurrentPalette.IsLight, roundedCorners: Config.CompactPillMode);

        BarChrome.Background = new SolidColorBrush(CurrentPalette.GlassSurface);
        BarChrome.BorderBrush = new SolidColorBrush(CurrentPalette.SubtleBorder);

        var textBrush = new SolidColorBrush(CurrentPalette.PrimaryText);
        TxtLiveBanner.Foreground = textBrush;
        TxtHeard.Foreground = textBrush;
        TxtAction.Foreground = textBrush;
        TxtLatencyTag.Foreground = new SolidColorBrush(CurrentPalette.SecondaryText);
        TxtPromptBadge.Foreground = new SolidColorBrush(CurrentPalette.Accent);
        Brush chipBg = CurrentPalette.IsLight
            ? new SolidColorBrush(Color.FromArgb(235, 226, 232, 240))
            : new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
        Brush chipBorder = CurrentPalette.IsLight
            ? new SolidColorBrush(Color.FromArgb(90, 15, 23, 42))
            : new SolidColorBrush(CurrentPalette.SpecularBorder);
        TxtActionBadge.Foreground = new SolidColorBrush(CurrentPalette.IsLight
            ? Color.FromRgb(4, 120, 87)
            : Color.FromRgb(52, 211, 153));

        foreach (var btn in new[] { BtnContextChip, BtnNumbers, BtnGrid, BtnHelp, BtnAppsStudio, BtnLangQuick, BtnVoiceQuick, BtnDockMode, BtnOpenStudio, BtnMinimizeTray })
        {
            btn.Background = chipBg;
            btn.BorderBrush = chipBorder;
            btn.Foreground = textBrush;
        }

        CenterTranscriptCapsule.Background = chipBg;
        CenterTranscriptCapsule.BorderBrush = chipBorder;
        WaveCapsule.Background = chipBg;
        WaveCapsule.BorderBrush = chipBorder;

        SyncTopBarLabels();
        OnThemeChanged?.Invoke(CurrentPalette);
    }

    private void PlayEntranceAnimation()
    {
        var slide = new DoubleAnimation(-48, 0, TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        EntranceTranslate.BeginAnimation(TranslateTransform.YProperty, slide);

        if (Resources["BreathingHaloStoryboard"] is Storyboard sb)
        {
            sb.Begin(this, true);
        }
    }

    private void AnimateBannerMessage(string message)
    {
        TxtLiveBanner.Text = message;
        TxtHeard.Text = message;
        var fade = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(180));
        TxtHeard.BeginAnimation(OpacityProperty, fade);
    }

    private void ShowIdleReadyState()
    {
        _helpOpen = false;
        bool sl = Config.EffectiveUiLanguage == "sl" || Config.Language == "sl";
        TxtPromptBadge.Text = sl ? "SLIŠANO" : "HEARD";
        TxtHeard.Text = sl
            ? "Recite ukaz — Odpri Chrome"
            : "Say a command — Open Chrome";

        if (CurrentState == ListeningState.Off)
        {
            bool hasMic = AudioService.HasInputDevice();
            TxtActionBadge.Text = sl ? "MIKROFON" : "MIC OFF";
            TxtActionBadge.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
            TxtAction.Text = hasMic
                ? (sl ? "Kliknite gumb mikrofona ali pritisnite Ctrl+Shift+Space." : "Click the microphone button or press Ctrl+Shift+Space.")
                : (sl ? "Ni mikrofona. Priključite ga ali odprite Studio in preizkusite ukaz." : "No microphone found. Plug one in, or open Studio and try a command.");
            return;
        }

        TxtActionBadge.Text = sl ? "PRIPRAVLJEN" : "READY";
        TxtActionBadge.Foreground = new SolidColorBrush(CurrentPalette.IsLight
            ? Color.FromRgb(4, 120, 87)
            : Color.FromRgb(52, 211, 153));
        TxtAction.Text = sl
            ? "VoxPilot naredi, kar rečete. Angleščina in slovenščina delujeta."
            : "VoxPilot acts on what you say. English and Slovenian both work.";
    }

    private void ShowHeardAndAction(string heard, string action, bool handled)
    {
        bool sl = Config.EffectiveUiLanguage == "sl" || Config.Language == "sl";
        TxtHeard.Text = string.IsNullOrWhiteSpace(heard) ? TxtHeard.Text : heard;
        if (handled)
        {
            TxtActionBadge.Text = sl ? "NAREJENO" : "DONE";
            TxtActionBadge.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            TxtAction.Text = action;
        }
        else
        {
            TxtActionBadge.Text = sl ? "NI UKAZA" : "NO ACTION";
            TxtActionBadge.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            TxtAction.Text = sl
                ? $"Slišal sem \"{heard}\", a tega ukaza ne poznam. Poskusite: Odpri Chrome, Zapri zavihek, Pomakni dol."
                : $"Heard \"{heard}\", but that is not a command I know. Try: Open Chrome, Close tab, Scroll down.";
        }
    }

    private void OnBarSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        OsController.MakeWindowNonActivating(_hwnd);

        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);

        NativeOsController.RegisterHotKey(_hwnd, 101, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, 0x20);
        NativeOsController.RegisterHotKey(_hwnd, 102, MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, 0x20);
        NativeOsController.RegisterHotKey(_hwnd, 103, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, 0x47);

        ApplyBarPositionAndDock();
        RefreshVisualTheme();
    }

    private async void OnBarLoaded(object sender, RoutedEventArgs e)
    {
        InitSystemTray();
        PlayEntranceAnimation();
        SyncTopBarLabels();

        AudioService.OnAudioLevel += rms =>
        {
            _smoothedRms = (_smoothedRms * 0.58) + (rms * 0.42);
        };
        AudioService.OnSpeechGateChanged += active =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (active && CurrentState == ListeningState.Listening)
                {
                    TxtPromptBadge.Text = "SPEAKING";
                    TxtPromptBadge.Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                }
                else
                {
                    TxtPromptBadge.Text = CurrentState == ListeningState.Standby ? "STANDBY" : "HEARD";
                    TxtPromptBadge.Foreground = new SolidColorBrush(CurrentPalette.Accent);
                }
            });
        };
        AudioService.OnUtteranceCaptured += OnUtteranceCapturedAsync;

        WhisperClient.OnModelStatus += (detail, pct) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (pct >= 100)
                {
                    _speechReady = true;
                    ShowIdleReadyState();
                }
                else if (!_speechReady && !string.IsNullOrWhiteSpace(detail))
                {
                    AnimateBannerMessage($"{L("Local AI")}: {detail}");
                }
            });
        };

        var uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(48) };
        uiTimer.Tick += (_, _) => UpdateWaveformBars();
        uiTimer.Start();

        var contextTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        contextTimer.Tick += (_, _) => RefreshSmartFocusContext();
        contextTimer.Start();

        AnimateBannerMessage(L("Starting speech recognition..."));
        var activeVoice = Config.GetActiveVoice();
        _ = Task.Run(async () =>
        {
            await OsController.ScanInstalledAppsAsync(Config);
            await WhisperClient.StartAsync(Config.ModelId, Config.EcoMode, activeVoice.KokoroVoiceId);
            Dispatcher.Invoke(() =>
            {
                _speechReady = true;
                ShowIdleReadyState();
                _studioWindow?.RefreshAppsList();
            });
        });

        SetListeningState(ListeningState.Listening, playChime: false);
        await Task.CompletedTask;
    }

    public void ApplyBarPositionAndDock()
    {
        if (_hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var scr = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        if (Config.CompactPillMode)
        {
            OsController.RemoveAppBar(_hwnd);
            double pillWidth = Math.Min(1280, (scr.Width / dpi.DpiScaleX) - 44);
            Width = pillWidth;
            Height = 92;
            Left = (scr.Left / dpi.DpiScaleX) + (((scr.Width / dpi.DpiScaleX) - pillWidth) / 2.0);
            Top = (scr.Top / dpi.DpiScaleY) + 10;
            BarChrome.CornerRadius = new CornerRadius(25);
            BarChrome.BorderThickness = new Thickness(1);
            BtnDockMode.Content = "⧉ Island Pill";
        }
        else
        {
            int physHeight = (int)Math.Round(96 * dpi.DpiScaleY);
            var rc = OsController.UpdateTopAppBar(_hwnd, physHeight, Config.DockReserveWorkArea);
            Left = rc.Left / dpi.DpiScaleX;
            Top = rc.Top / dpi.DpiScaleY;
            Width = (rc.Right - rc.Left) / dpi.DpiScaleX;
            Height = 96;
            BarChrome.CornerRadius = new CornerRadius(0);
            BarChrome.BorderThickness = new Thickness(0, 0, 0, 1);
            BtnDockMode.Content = Config.DockReserveWorkArea ? "⤒ Docked" : "⤒ Overlay";
        }

        WindowsThemeAndGlassService.ApplyAcrylicBlur(this, CurrentPalette.IsLight, roundedCorners: Config.CompactPillMode);
    }

    public void SaveAndSyncConfig()
    {
        AudioService.VadThreshold = Config.VadThreshold;
        AudioService.SilenceHoldMs = Config.SilenceHoldMs;
        Config.Save(_configPath);
        RefreshVisualTheme();
    }

    public void SyncTopBarLabels()
    {
        var accent = CurrentPalette.Accent;
        var loc = UiLocalizationService.Get(Config.EffectiveUiLanguage);

        switch (CurrentState)
        {
            case ListeningState.Listening:
                BtnMicPill.Content = _isTranscribing ? loc.Thinking : loc.Listening;
                var listenGrad = new LinearGradientBrush(
                    Color.FromRgb(16, 185, 129),
                    Color.FromRgb(accent.R, accent.G, accent.B),
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(1, 1));
                BtnMicPill.Tag = listenGrad;
                MicGlowHalo.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                MicGlowHalo.Visibility = Visibility.Visible;
                break;

            case ListeningState.Standby:
                BtnMicPill.Content = loc.Standby;
                BtnMicPill.Tag = new LinearGradientBrush(
                    Color.FromRgb(217, 119, 6),
                    Color.FromRgb(180, 83, 9),
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(1, 1));
                MicGlowHalo.Background = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                MicGlowHalo.Visibility = Visibility.Visible;
                break;

            case ListeningState.Off:
                BtnMicPill.Content = loc.MicOff;
                BtnMicPill.Tag = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                MicGlowHalo.Visibility = Visibility.Collapsed;
                break;
        }

        // Localize Top Bar Buttons dynamically!
        BtnNumbers.Content = loc.NumbersBtn;
        BtnGrid.Content = loc.GridBtn;
        BtnAppsStudio.Content = loc.AppsBtn;
        BtnOpenStudio.Content = loc.StudioBtn;
        BtnDockMode.Content = Config.CompactPillMode ? loc.IslandBtn : loc.DockedBtn;

        BtnLangQuick.Content = Config.Language switch
        {
            "sl" => "Slovenščina",
            "en" => "English",
            "auto" => "Auto · EN/SL",
            _ => Config.Language.ToUpperInvariant()
        };
        BtnHelp.Content = Config.EffectiveUiLanguage == "sl" ? "Kaj lahko rečem?" : "What can I say?";
        TxtPromptBadge.Text = Config.EffectiveUiLanguage == "sl" ? "SLIŠANO" : "HEARD";

        var v = Config.GetActiveVoice();
        string shortVoice = v.Name.Split('—')[0].Trim();
        BtnVoiceQuick.Content = Config.TalkbackEnabled ? $"🔊 {shortVoice}" : $"🔇 {shortVoice}";

        RefreshSmartFocusContext();
        LocalizeChrome();
        _studioWindow?.ApplyLocalizedUi(loc);
    }

    private string _chromeLang = "";

    /// <summary>Tooltips + tray menu follow the active language (only re-done when it changes).</summary>
    private void LocalizeChrome()
    {
        string lang = Config.EffectiveUiLanguage;
        if (lang == _chromeLang) return;
        _chromeLang = lang;
        UiText.ApplyToTree(this, lang);
        UiText.ApplyToTree(_overlayWindow, lang);
        if (_trayIcon?.ContextMenuStrip != null)
        {
            foreach (ToolStripItem item in _trayIcon.ContextMenuStrip.Items)
            {
                if (item.Tag is string english) item.Text = UiText.T(english, lang);
            }
        }
    }

    private string L(string english) => UiText.T(english, Config.EffectiveUiLanguage);

    private void RefreshSmartFocusContext()
    {
        _latestFocus = OsController.InspectFocusContext();
        string procShort = string.IsNullOrWhiteSpace(_latestFocus.ProcessName) ? "Windows" : _latestFocus.ProcessName;
        var loc = UiLocalizationService.Get(Config.EffectiveUiLanguage);

        if (Config.ContextMode == ContextMode.DictationOnly)
        {
            ContextDot.Fill = new SolidColorBrush(Color.FromRgb(168, 85, 247));
            TxtContextChip.Text = string.Format(loc.DictateOnly, procShort);
        }
        else if (Config.ContextMode == ContextMode.CommandOnly)
        {
            ContextDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            TxtContextChip.Text = string.Format(loc.CommandsOnly, procShort);
        }
        else if (_latestFocus.IsTextInputFocused)
        {
            ContextDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            TxtContextChip.Text = string.Format(loc.AutoTypingIn, procShort);
        }
        else
        {
            ContextDot.Fill = new SolidColorBrush(CurrentPalette.Accent);
            TxtContextChip.Text = string.Format(loc.AutoControlling, procShort);
        }
    }

    private void UpdateWaveformBars()
    {
        double target = (CurrentState == ListeningState.Off) ? 0 : Math.Min(1.0, _smoothedRms * 16.5);
        _animLevel += (target - _animLevel) * 0.38;

        double t = Environment.TickCount64 / 170.0;
        double idleMotion = CurrentState == ListeningState.Listening ? 0.08 : 0.02;

        Brush barGrad = CurrentState == ListeningState.Standby
            ? new SolidColorBrush(Color.FromRgb(251, 191, 36))
            : new LinearGradientBrush(
                Color.FromRgb(52, 211, 153),
                CurrentPalette.Accent,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(0, 1));

        var rects = new[] { Wave1, Wave2, Wave3, Wave4, Wave5, Wave6, Wave7 };
        double[] weights = { 0.45, 0.72, 0.95, 1.15, 0.92, 0.70, 0.44 };

        for (int i = 0; i < rects.Length; i++)
        {
            rects[i].Fill = barGrad;
            double ripple = Math.Abs(Math.Sin(t + i * 0.65)) * idleMotion;
            double h = 4.0 + ((_animLevel + ripple) * 16.0 * weights[i]);
            rects[i].Height = Math.Clamp(h, 4.0, 20.0);
        }
    }

    public void SetListeningState(ListeningState nextState, bool playChime = true)
    {
        try
        {
            if (nextState == ListeningState.Off)
            {
                AudioService.StopMicrophone();
                CurrentState = ListeningState.Off;
                AnimateBannerMessage(L("Microphone off • Click Listening pill or press Ctrl+Shift+Space to wake"));
            }
            else
            {
                AudioService.StartMicrophone();
                bool woke = CurrentState != ListeningState.Listening && nextState == ListeningState.Listening;
                CurrentState = nextState;

                if (playChime)
                {
                    AudioService.PlayStateChime(wakingUp: nextState == ListeningState.Listening);
                }

                if (nextState == ListeningState.Standby)
                {
                    AnimateBannerMessage(UiLocalizationService.Get(Config.EffectiveUiLanguage).StandbyBanner);
                }
                else if (woke)
                {
                    AnimateBannerMessage(L("Awake & listening • Focus any text field to auto-type, or speak a command"));
                }
            }
        }
        catch (Exception)
        {
            CurrentState = ListeningState.Off;
            ShowIdleReadyState();
        }

        SyncTopBarLabels();
    }

    private async void OnUtteranceCapturedAsync(byte[] pcm16Bytes)
    {
        if (CurrentState == ListeningState.Off) return;

        // Previously, anything said while the previous phrase was still being transcribed was silently
        // dropped ("it didn't listen"). Now phrases are queued and processed in order (max 3 waiting).
        if (Interlocked.Increment(ref _queuedUtterances) > 3)
        {
            Interlocked.Decrement(ref _queuedUtterances);
            return;
        }

        var sinceSpeechEnd = System.Diagnostics.Stopwatch.StartNew();
        await _transcribeGate.WaitAsync();
        _isTranscribing = true;
        _ = Dispatcher.BeginInvoke(() =>
        {
            SyncTopBarLabels();
            TxtActionBadge.Text = Config.EffectiveUiLanguage == "sl" ? "POSLUŠAM" : "WORKING";
            TxtAction.Text = Config.EffectiveUiLanguage == "sl" ? "Prepoznavam, kar ste rekli..." : "Recognizing what you said...";
        });

        try
        {
            if (CurrentState == ListeningState.Off) return;

            var stt = await WhisperClient.TranscribePcm16kAsync(
                pcm16Bytes,
                Config.ModelId,
                Config.Language,
                Config.TranslateToEnglish,
                Config.EcoMode,
                Config.EffectiveAutoLanguages,
                string.IsNullOrWhiteSpace(Config.LastDetectedLanguage) ? "en" : Config.LastDetectedLanguage);

            RecognitionLog.Write(
                $"heard [{stt.DetectedLanguage}] {(int)sinceSpeechEnd.ElapsedMilliseconds}ms {stt.DurationSec:0.0}s " +
                $"nospeech={stt.NoSpeechProb?.ToString("0.00") ?? "-"} logprob={stt.AvgLogprob?.ToString("0.00") ?? "-"}" +
                $"{(stt.Rejected ? " REJECTED-AS-NOISE" : "")}{(stt.Skipped ? " SKIPPED" : "")} " +
                $"raw=\"{stt.RawText}\" text=\"{stt.Text}\"");

            if (stt.Skipped || string.IsNullOrWhiteSpace(stt.Text)) return;

            // UI Automation focus inspection can take 50–300 ms (and can stall on busy apps); doing it on the
            // UI thread froze the bar. Inspect on a worker thread, then hand the snapshot to the brain.
            FocusContextInfo focusSnapshot;
            try { focusSnapshot = await Task.Run(() => OsController.InspectFocusContext()); }
            catch { focusSnapshot = new FocusContextInfo(); }

            // Unclear short command → score the closest known commands against the audio itself.
            string recognized = await CommandRescorer.ImproveAsync(
                WhisperClient, stt.Text, CurrentState, Config, focusSnapshot.IsTextInputFocused,
                payload => OsController.FindBestMatchingApp(payload, allowSoundAlike: true) != null);

            await Dispatcher.InvokeAsync(() =>
            {
                // Morph UI & voice language in Auto-Detect mode — but only after the same language was heard
                // twice in a row, so one misdetected short command doesn't flip the whole UI.
                if (Config.Language == "auto" && !string.IsNullOrWhiteSpace(stt.DetectedLanguage))
                {
                    string det = stt.DetectedLanguage.ToLowerInvariant();
                    if (det == _pendingDetectedLanguage &&
                        !string.Equals(Config.LastDetectedLanguage, det, StringComparison.OrdinalIgnoreCase))
                    {
                        Config.LastDetectedLanguage = det;
                        SyncTopBarLabels();
                    }
                    _pendingDetectedLanguage = det;
                }
                ExecuteRecognizedSpeech(recognized, (int)sinceSpeechEnd.ElapsedMilliseconds, focusSnapshot);
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => AnimateBannerMessage($"{UiText.T("Recognition notice", Config.EffectiveUiLanguage)}: {ex.Message}"));
        }
        finally
        {
            _isTranscribing = false;
            Interlocked.Decrement(ref _queuedUtterances);
            _transcribeGate.Release();
            _ = Dispatcher.BeginInvoke(SyncTopBarLabels);
        }
    }

    public void ExecuteRecognizedSpeech(string text, int latencyMs = 0, FocusContextInfo? focus = null)
    {
        var focusSnapshot = focus ?? OsController.InspectFocusContext();
        var decision = Brain.ProcessUtterance(text, CurrentState, Config, focusSnapshot);
        RecognitionLog.Write(
            $"  → [{CurrentState}{(focusSnapshot.IsTextInputFocused ? ", text field" : "")}] {decision.ActionCategory}: {decision.StatusFeedback}");

        if (decision.NewListeningState.HasValue)
        {
            SetListeningState(decision.NewListeningState.Value, playChime: true);
        }

        if (decision.NewContextMode.HasValue)
        {
            Config.ContextMode = decision.NewContextMode.Value;
            SaveAndSyncConfig();
        }

        if (decision.ConfigUpdated)
        {
            SaveAndSyncConfig();
            _studioWindow?.RefreshAppsList();
        }

        ApplyOverlayRequest(decision.OverlayChange);

        if (!string.IsNullOrWhiteSpace(decision.AgentGlowLabel))
        {
            _overlayWindow.PulseAgentAction(decision.AgentGlowLabel);
        }

        ShowHeardAndAction(text, string.IsNullOrWhiteSpace(decision.StatusFeedback) ? text : decision.StatusFeedback, decision.Handled);
        TxtLatencyTag.Text = latencyMs > 0 ? $"{latencyMs} ms" : "";

        OnActivityLogged?.Invoke(text, decision.StatusFeedback, latencyMs);

        // Assistant answers are spoken even with action talkback off when they ARE the answer (time, weather...).
        bool isAnswer = decision.ActionCategory == "Assistant";
        if ((Config.TalkbackEnabled || isAnswer) && !string.IsNullOrWhiteSpace(decision.TalkbackText))
        {
            SpeakReply(decision.TalkbackText, decision.TalkbackLanguage ?? Config.EffectiveUiLanguage);
        }

        if (decision.FollowUpUtterances is { Count: > 0 } followUps)
        {
            _ = RunFollowUpsAsync(followUps, decision.FollowUpDelayMs);
        }
    }

    private void SpeakReply(string text, string lang)
    {
        var voice = Config.GetActiveVoice();
        string spoken = string.IsNullOrWhiteSpace(voice.PrefixPhrase) ? text : $"{voice.PrefixPhrase.Trim()} {text}";
        _ = AudioService.SpeakTalkbackAsync(spoken, voice, WhisperClient, lang);
    }

    /// <summary>Runs the remaining steps of a chained command one after another on the UI thread.</summary>
    private async Task RunFollowUpsAsync(List<string> steps, int firstDelayMs)
    {
        int delay = firstDelayMs;
        foreach (var step in steps)
        {
            await Task.Delay(delay);
            if (CurrentState != ListeningState.Listening) return;
            await Dispatcher.InvokeAsync(() => ExecuteRecognizedSpeech(step));
            delay = System.Text.RegularExpressions.Regex.IsMatch(NativeOsController.NormalizeText(step),
                @"^(?:open|launch|start|go to|odpri|zaženi|zazeni|pojdi na)\b") ? 1600 : 450;
        }
    }

    /// <summary>Timer / alarm / reminder fired, or a weather answer arrived (worker thread).</summary>
    private void OnAssistantAnnounce(string text, string lang, bool urgent)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            AnimateBannerMessage(urgent ? $"⏰  {text}" : text);
            OnActivityLogged?.Invoke(urgent ? "⏰" : "☁", text, 0);
            if (urgent)
            {
                _trayIcon?.ShowBalloonTip(8000, "VoxPilot", text, ToolTipIcon.Info);
                for (int i = 0; i < 3; i++)
                {
                    AudioService.PlayStateChime(wakingUp: true);
                    await Task.Delay(700);
                }
            }
            SpeakReply(text, lang);
        });
    }

    private void ApplyOverlayRequest(OverlayRequest req)
    {
        if (req == OverlayRequest.ShowNumbers)
        {
            var badges = OsController.ScanClickableElements();
            _overlayWindow.ShowNumberBadges(badges);
            Brain.IsNumbersOverlayVisible = true;
            Brain.IsGridOverlayVisible = false;
        }
        else if (req == OverlayRequest.ShowGrid)
        {
            _overlayWindow.ShowNineZoneGrid();
            Brain.IsGridOverlayVisible = true;
            Brain.IsNumbersOverlayVisible = false;
        }
        else if (req == OverlayRequest.HideAll)
        {
            _overlayWindow.HideOverlays();
            Brain.IsNumbersOverlayVisible = false;
            Brain.IsGridOverlayVisible = false;
        }
    }

    private void BtnMicPill_Click(object sender, RoutedEventArgs e)
    {
        SetListeningState(CurrentState == ListeningState.Listening ? ListeningState.Standby : ListeningState.Listening);
    }

    private void BtnMicPill_RightClick(object sender, MouseButtonEventArgs e)
    {
        SetListeningState(CurrentState == ListeningState.Off ? ListeningState.Listening : ListeningState.Off);
    }

    private void BtnContextChip_Click(object sender, RoutedEventArgs e)
    {
        Config.ContextMode = Config.ContextMode switch
        {
            ContextMode.Auto => ContextMode.DictationOnly,
            ContextMode.DictationOnly => ContextMode.CommandOnly,
            _ => ContextMode.Auto
        };
        SaveAndSyncConfig();
    }

    private void BtnNumbers_Click(object sender, RoutedEventArgs e)
        => ApplyOverlayRequest(Brain.IsNumbersOverlayVisible ? OverlayRequest.HideAll : OverlayRequest.ShowNumbers);

    private void BtnGrid_Click(object sender, RoutedEventArgs e)
        => ApplyOverlayRequest(Brain.IsGridOverlayVisible ? OverlayRequest.HideAll : OverlayRequest.ShowGrid);

    private void BtnAppsStudio_Click(object sender, RoutedEventArgs e) => OpenControlStudio(tabIndex: 0);
    private void BtnLangQuick_Click(object sender, RoutedEventArgs e)
    {
        Config.Language = Config.Language switch
        {
            "auto" => "en",
            "en" => "sl",
            _ => "auto"
        };
        Config.LastDetectedLanguage = Config.Language == "auto" ? "en" : Config.Language;
        Config.AutoLanguages ??= new System.Collections.Generic.List<string>();
        if (!Config.AutoLanguages.Contains("en")) Config.AutoLanguages.Add("en");
        if (!Config.AutoLanguages.Contains("sl")) Config.AutoLanguages.Insert(0, "sl");
        SaveAndSyncConfig();
        ShowIdleReadyState();
    }

    private void BtnLangQuick_RightClick(object sender, MouseButtonEventArgs e) => OpenControlStudio(tabIndex: 3);

    private void BtnHelp_Click(object sender, RoutedEventArgs e)
    {
        if (_helpOpen)
        {
            ShowIdleReadyState();
            return;
        }

        _helpOpen = true;
        bool sl = Config.EffectiveUiLanguage == "sl" || Config.Language == "sl";
        TxtPromptBadge.Text = sl ? "SLIŠANO" : "HEARD";
        TxtHeard.Text = sl
            ? "Odpri Chrome · Zapri zavihek · Pomakni dol · Koliko je ura"
            : "Open Chrome · Close tab · Scroll down · What time is it";
        TxtActionBadge.Text = sl ? "PRIMERI" : "EXAMPLES";
        TxtActionBadge.Foreground = new SolidColorBrush(CurrentPalette.Accent);
        TxtAction.Text = sl
            ? "Odpri beležnico · Pokaži številke · Posnetek zaslona · Zbudi se. Kliknite znova za zaprtje."
            : "Open Notepad · Show numbers · Take a screenshot · Wake up. Click again to close.";
    }
    private void BtnVoiceQuick_Click(object sender, RoutedEventArgs e) => OpenControlStudio(tabIndex: 1);

    private void BtnVoiceQuick_RightClick(object sender, MouseButtonEventArgs e)
    {
        Config.TalkbackEnabled = !Config.TalkbackEnabled;
        SaveAndSyncConfig();
    }

    private void BtnDockMode_Click(object sender, RoutedEventArgs e)
    {
        if (!Config.CompactPillMode)
        {
            Config.CompactPillMode = true;
        }
        else
        {
            Config.CompactPillMode = false;
            Config.DockReserveWorkArea = true;
        }
        SaveAndSyncConfig();
        ApplyBarPositionAndDock();
        PlayEntranceAnimation();
    }

    private void BtnOpenStudio_Click(object sender, RoutedEventArgs e) => OpenControlStudio(tabIndex: 0);

    private void BtnMinimizeTray_Click(object sender, RoutedEventArgs e)
    {
        OsController.RemoveAppBar(_hwnd);
        Hide();
        _trayIcon?.ShowBalloonTip(2000, L("VoxPilot Active in Tray"), L("Press Ctrl+Shift+Space or double-click the VoxPilot icon to show the bar."), ToolTipIcon.Info);
    }

    public void OpenControlStudio(int tabIndex = 0)
    {
        if (_studioWindow == null || !_studioWindow.IsLoaded)
        {
            _studioWindow = new ControlStudioWindow(this);
            _studioWindow.Show();
        }
        else
        {
            if (!_studioWindow.IsVisible) _studioWindow.Show();
            _studioWindow.Activate();
        }
        _studioWindow.SelectTab(tabIndex);
        PlaceStudioInWorkArea();
    }

    private void PlaceStudioInWorkArea()
    {
        if (_studioWindow == null) return;
        var work = SystemParameters.WorkArea;
        double barBottom = Math.Max(Top + Height, work.Top);
        double top = barBottom + 8;
        double maxHeight = Math.Max(360, work.Bottom - top - 8);
        _studioWindow.MinHeight = Math.Min(_studioWindow.MinHeight, maxHeight);
        _studioWindow.Height = Math.Min(600, maxHeight);
        _studioWindow.Width = Math.Min(980, Math.Max(720, work.Width - 24));
        _studioWindow.Left = work.Left + Math.Max(8, (work.Width - _studioWindow.Width) / 2);
        _studioWindow.Top = top;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == 101)
            {
                if (!IsVisible) { Show(); ApplyBarPositionAndDock(); PlayEntranceAnimation(); }
                SetListeningState(CurrentState == ListeningState.Listening ? ListeningState.Standby : ListeningState.Listening);
                handled = true;
            }
            else if (id == 102)
            {
                Config.ContextMode = Config.ContextMode == ContextMode.DictationOnly ? ContextMode.Auto : ContextMode.DictationOnly;
                SaveAndSyncConfig();
                if (CurrentState != ListeningState.Listening) SetListeningState(ListeningState.Listening);
                handled = true;
            }
            else if (id == 103)
            {
                ApplyOverlayRequest(Brain.IsNumbersOverlayVisible ? OverlayRequest.HideAll : OverlayRequest.ShowNumbers);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void InitSystemTray()
    {
        Icon appIcon = SystemIcons.Application;
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/voxpilot.ico"));
            if (streamInfo != null) appIcon = new Icon(streamInfo.Stream);
        }
        catch { }

        _trayIcon = new NotifyIcon
        {
            Icon = appIcon,
            Text = "VoxPilot — Native Windows Voice OS",
            Visible = true
        };

        var menu = new ContextMenuStrip();
        void AddItem(string english, Action onClick)
        {
            var item = menu.Items.Add(L(english), null, (_, _) => Dispatcher.Invoke(onClick));
            item.Tag = english;
        }
        AddItem("Show Top Voice Bar", () => { Show(); ApplyBarPositionAndDock(); PlayEntranceAnimation(); });
        AddItem("Open Glass Studio", () => OpenControlStudio(0));
        menu.Items.Add(new ToolStripSeparator());
        AddItem("Listening Mode", () => SetListeningState(ListeningState.Listening));
        AddItem("Standby Mode", () => SetListeningState(ListeningState.Standby));
        AddItem("Microphone Off", () => SetListeningState(ListeningState.Off));
        menu.Items.Add(new ToolStripSeparator());
        AddItem("Exit VoxPilot", ExitApplication);

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(() => { Show(); ApplyBarPositionAndDock(); PlayEntranceAnimation(); });
    }

    public void ExitApplication()
    {
        _exiting = true;
        Close();
        Application.Current.Shutdown();
    }

    private void OnBarClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            BtnMinimizeTray_Click(this, new RoutedEventArgs());
            return;
        }

        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        Brain.Skills.Announce -= OnAssistantAnnounce;
        Brain.Skills.Dispose();

        if (_hwnd != IntPtr.Zero)
        {
            NativeOsController.UnregisterHotKey(_hwnd, 101);
            NativeOsController.UnregisterHotKey(_hwnd, 102);
            NativeOsController.UnregisterHotKey(_hwnd, 103);
            OsController.RemoveAppBar(_hwnd);
        }

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        _overlayWindow.Close();
        _studioWindow?.ForceClose();
        AudioService.Dispose();
        WhisperClient.Dispose();
    }
}
