using System.Diagnostics;
using System.Threading.Channels;
using VoxPilot.Core;
using VoxPilot.Models;

namespace VoxPilot.Services;

/// <summary>
/// Runs VoxPilot: microphone → phrase → wake check → recognition → action → reply. Windows only show what this class
/// reports. Recognition and actions run on one background queue, so phrases are handled in order and the interface
/// never freezes while a busy app answers.
/// </summary>
public sealed class AssistantHost : IDisposable
{
    private const int MaxWaitingPhrases = 3;
    private const int DictationAwakeSeconds = 60;

    private sealed record HeardPhrase(long Id, SpeechPhrase Audio, bool IsOpening, bool WasAsleep);

    private readonly SpeechSegmenter _segmenter = new() { OpeningMs = WakeGate.OpeningMs };
    private readonly WakeGate _wakeGate = new();
    private readonly Channel<HeardPhrase> _phrases = Channel.CreateUnbounded<HeardPhrase>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _quit = new();
    private readonly System.Threading.Timer _sleepTimer, _unloadTimer;
    private readonly int _totalRamMb;
    private readonly object _stateLock = new();

    private long _phraseId, _openingCheckedId = -1, _wokenId = -1;
    private int _wakeEndMs;
    private int _waiting;
    private volatile bool _busy, _suspended, _locked, _held, _modelReady;
    private int _loadedThreads;
    private string _deviceSignature = "";
    private UndoStep? _undo;

    public AppConfig Config { get; }
    public NativeOsController Os { get; } = new();
    public SmartVoiceBrain Brain { get; }
    public MicrophoneService Microphone { get; } = new();
    public SpeechWorkerClient Worker { get; } = new();
    public TalkbackService Talkback { get; }
    public SystemWatcher Watcher { get; }
    public PowerPlan Plan { get; private set; }
    public MachineState Machine { get; private set; }

    public ListeningState State { get; private set; } = ListeningState.Off;
    public AssistantView View { get; private set; } = new(AssistantPhase.Preparing);
    /// <summary>The user switched the microphone off, and only the user switches it on again.</summary>
    public bool Muted { get; private set; }

    public event Action<AssistantView>? ViewChanged;
    /// <summary>Loudness 0..1 and the current speech gate, about 20 times a second while the microphone is open.</summary>
    public event Action<double, double>? LevelChanged;
    public event Action<OverlayRequest, List<UiNumberBadge>>? OverlayRequested;
    /// <summary>Transcript, what was done, milliseconds from end of speech to action.</summary>
    public event Action<string, string, int>? ActivityLogged;
    public event Action? PlanChanged;
    public event Action? AppsChanged;
    public event Action? ConfigChanged;
    /// <summary>A timer, alarm or reminder is due.</summary>
    public event Action<string>? AlertRaised;
    public event Action<ModelStatus>? ModelStatusChanged;

    public AssistantHost(AppConfig config)
    {
        Config = config;
        RecognitionLog.Enabled = config.KeepRecognitionLog;
        Talkback = new TalkbackService(Worker);
        Brain = new SmartVoiceBrain(Os, AppPaths.Data);
        Brain.Skills.Announce += OnAnnounce;
        Watcher = new SystemWatcher(Os.ReadBattery);
        _totalRamMb = (int)Math.Min(int.MaxValue, Os.GetMemoryTelemetry().totalRamMb);
        Machine = Watcher.ReadMachine(_totalRamMb);
        Plan = PowerPlan.For(Machine, config.AdaptToPower);
        _sleepTimer = new System.Threading.Timer(_ => OnAwakeTimeout(), null, Timeout.Infinite, Timeout.Infinite);
        _unloadTimer = new System.Threading.Timer(_ => _ = UnloadWhenIdleAsync(), null, Timeout.Infinite, Timeout.Infinite);

        _segmenter.SpeechChanged += OnSpeechChanged;
        _segmenter.PhraseOpening += p => OnPhrase(p, opening: true);
        _segmenter.PhraseCompleted += p => OnPhrase(p, opening: false);
        Microphone.FrameCaptured += OnFrame;
        Microphone.StatusChanged += OnMicrophoneStatus;
        Worker.ModelStatusChanged += OnModelStatus;

        Watcher.PowerChanged += RefreshPlan;
        Watcher.DevicesChanged += OnDevicesChanged;
        Watcher.Suspending += () => { _suspended = true; Microphone.Stop(); };
        Watcher.Resumed += OnResumed;
        Watcher.LockChanged += OnLockChanged;
        ApplyConfig();
    }

    #region Start, stop, settings

    public void Start()
    {
        _ = Task.Run(ProcessPhrasesAsync);
        _ = Task.Run(async () =>
        {
            await Os.ScanInstalledAppsAsync(Config);
            AppsChanged?.Invoke();
        });
        Show(AssistantPhase.Preparing, message: "Starting");
        GoToRest();
        _ = PreloadModelAsync();
    }

    /// <summary>Saves the settings and applies everything that can change while running.</summary>
    public void SaveConfig()
    {
        Config.Save(AppPaths.Config);
        ApplyConfig();
        RefreshPlan();
        ConfigChanged?.Invoke();
    }

    private void ApplyConfig()
    {
        _segmenter.Threshold = Config.VadThreshold;
        _segmenter.EndSilenceMs = Math.Clamp(Config.SilenceHoldMs, 300, 1500);
        RecognitionLog.Enabled = Config.KeepRecognitionLog;
        if (Microphone.WantedDevice != Config.MicrophoneName || Microphone.AvoidBluetooth != Config.AvoidBluetoothMic)
        {
            Microphone.WantedDevice = Config.MicrophoneName;
            Microphone.AvoidBluetooth = Config.AvoidBluetoothMic;
            Microphone.Restart();
        }
    }

    public void SetListenMode(ListenMode mode)
    {
        Config.ListenMode = mode;
        SaveConfig();
        GoToRest();
    }

    /// <summary>Hardware or power source changed: pick threads, wake checks and animations again.</summary>
    public void RefreshPlan()
    {
        Machine = Watcher.ReadMachine(_totalRamMb);
        var plan = PowerPlan.For(Machine, Config.AdaptToPower);
        if (plan == Plan) return;
        Plan = plan;
        _wakeGate.ChecksPerMinute = plan.WakeChecksPerMinute;
        PlanChanged?.Invoke();
        if (_modelReady && plan.RecognitionThreads != _loadedThreads) _ = PreloadModelAsync();
    }

    public async Task PreloadModelAsync()
    {
        int threads = Plan.RecognitionThreads;
        try
        {
            await Worker.LoadModelAsync(Config.ModelId, threads);
            _loadedThreads = threads;
            _modelReady = true;
            ScheduleUnload();
            if (View.Phase is AssistantPhase.Preparing) ShowResting();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            _modelReady = false;
            Show(AssistantPhase.Problem, message: ex.Message);
        }
    }

    public async Task ChangeModelAsync(string modelId)
    {
        Config.ModelId = modelId;
        _modelReady = false;
        SaveConfig();
        await PreloadModelAsync();
    }

    #endregion

    #region Sleeping, listening, microphone off

    private ListeningState RestingState => Config.ListenMode switch
    {
        ListenMode.PushToTalk => ListeningState.Off,
        ListenMode.Always => ListeningState.Listening,
        _ => ListeningState.Standby,
    };

    private void GoToRest() => SetState(Muted ? ListeningState.Off : RestingState, chime: false);

    /// <summary>Starts listening for a command.</summary>
    public void Wake(bool chime = true)
    {
        Muted = false;
        SetState(ListeningState.Listening, chime);
        if (!_modelReady) _ = PreloadModelAsync();
        KeepAwake();
    }

    /// <summary>Stops listening. In "always" mode this sleeps until the wake phrase, like saying "go to sleep".</summary>
    public void Sleep(bool chime = true)
    {
        Config.ContextMode = Config.ContextMode == ContextMode.DictationOnly ? ContextMode.Auto : Config.ContextMode;
        SetState(Config.ListenMode == ListenMode.PushToTalk ? ListeningState.Off : ListeningState.Standby, chime);
    }

    public void SetMuted(bool muted)
    {
        Muted = muted;
        GoToRest();
    }

    /// <summary>The shortcut went down. Returns true when it should act as push-to-talk while held.</summary>
    public bool HotkeyDown()
    {
        if (State == ListeningState.Listening && Config.ListenMode != ListenMode.Always) { Sleep(); return false; }
        if (State == ListeningState.Listening) { SetMuted(true); return false; }
        _held = true;
        Wake();
        return true;
    }

    /// <param name="heldMs">A short tap keeps listening; letting go after holding ends the sentence right away.</param>
    public void HotkeyUp(int heldMs)
    {
        _held = false;
        if (heldMs < 450) { KeepAwake(); return; }
        lock (_segmenter) _segmenter.Flush();
        KeepAwake(seconds: 3);
    }

    public void ToggleDictation()
    {
        Config.ContextMode = Config.ContextMode == ContextMode.DictationOnly ? ContextMode.Auto : ContextMode.DictationOnly;
        Config.Save(AppPaths.Config);
        ConfigChanged?.Invoke();
        if (Config.ContextMode == ContextMode.DictationOnly) Wake();
        else KeepAwake();
        ShowResting();
    }

    private void SetState(ListeningState next, bool chime)
    {
        ListeningState previous;
        lock (_stateLock) { previous = State; State = next; }

        if (next == ListeningState.Off || _locked || _suspended) Microphone.Stop();
        else Microphone.Start();

        if (next != ListeningState.Listening) _sleepTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (chime && previous != next && (next == ListeningState.Listening || previous == ListeningState.Listening))
            Talkback.PlayChime(waking: next == ListeningState.Listening);
        if (next != ListeningState.Listening) RequestOverlay(OverlayRequest.HideAll);
        ShowResting();
        ScheduleUnload();
    }

    /// <summary>Restarts the countdown after which VoxPilot goes back to sleep.</summary>
    private void KeepAwake(int seconds = 0)
    {
        if (Config.ListenMode == ListenMode.Always || State != ListeningState.Listening) return;
        if (seconds <= 0) seconds = Config.AwakeSeconds > 0 ? Config.AwakeSeconds : Plan.AwakeSeconds;
        if (Config.ContextMode == ContextMode.DictationOnly) seconds = Math.Max(seconds, DictationAwakeSeconds);
        _sleepTimer.Change(seconds * 1000, Timeout.Infinite);
    }

    private void OnAwakeTimeout()
    {
        if (State != ListeningState.Listening || Config.ListenMode == ListenMode.Always) return;
        // Still talking, still working, or the numbers are on screen waiting for an answer.
        if (_held || _busy || _segmenter.InSpeech || Talkback.IsAudible || Brain.IsNumbersOverlayVisible || Brain.IsGridOverlayVisible)
        {
            _sleepTimer.Change(2500, Timeout.Infinite);
            return;
        }
        if (Config.ContextMode == ContextMode.DictationOnly) Config.ContextMode = ContextMode.Auto;
        SetState(RestingState, chime: false);
    }

    private void ScheduleUnload() => _unloadTimer.Change(Plan.UnloadModelAfterSeconds * 1000L, Timeout.Infinite);

    private async Task UnloadWhenIdleAsync()
    {
        if (State == ListeningState.Listening || _busy) { ScheduleUnload(); return; }
        if (!_modelReady) return;
        _modelReady = false;
        // Without a wake phrase to wait for, nothing needs the worker at all.
        if (State == ListeningState.Off) Worker.Shutdown();
        else try { await Worker.UnloadModelAsync(); } catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { }
    }

    #endregion

    #region Laptop events

    private void OnResumed()
    {
        _suspended = false;
        Brain.Skills.Reschedule();
        RefreshPlan();
        lock (_segmenter) _segmenter.Reset();
        GoToRest();
        Microphone.Restart();
    }

    private void OnLockChanged(bool locked)
    {
        _locked = locked;
        // Nobody should be able to talk to a locked laptop.
        if (locked) Microphone.Stop();
        else if (!_suspended) GoToRest();
    }

    private void OnDevicesChanged()
    {
        // Plugging in a mouse raises the same event as a headset; only react when microphones changed.
        string signature = string.Join('|', MicrophoneService.ListDevices().Select(d => d.Name));
        if (signature == _deviceSignature) return;
        _deviceSignature = signature;
        Microphone.Restart();
        ConfigChanged?.Invoke();
    }

    private void OnMicrophoneStatus(MicrophoneStatus status)
    {
        switch (status)
        {
            case MicrophoneStatus.Open:
                lock (_segmenter) _segmenter.Reset();
                if (View.Phase == AssistantPhase.Problem) ShowResting();
                break;
            case MicrophoneStatus.NoDevice when State != ListeningState.Off:
                Show(AssistantPhase.Problem, message: "No microphone found. Connect one and it starts by itself.");
                break;
            case MicrophoneStatus.Blocked when State != ListeningState.Off:
                Show(AssistantPhase.Problem, message: "The microphone is in use or blocked in Windows privacy settings.");
                break;
        }
    }

    private void OnModelStatus(ModelStatus status)
    {
        ModelStatusChanged?.Invoke(status);
        if (status.Phase == ModelPhase.Downloading)
            Show(AssistantPhase.Preparing, message: "Downloading the speech model", percent: status.Percent);
        else if (status.Phase == ModelPhase.Failed)
            Show(AssistantPhase.Problem, message: "The speech model could not be loaded. Check the internet connection.");
    }

    #endregion

    #region Hearing

    private void OnFrame(short[] frame)
    {
        double rms = SpeechSegmenter.Rms(frame);
        LevelChanged?.Invoke(Math.Min(1, rms * 14), Math.Min(1, _segmenter.Gate * 14));
        lock (_segmenter)
        {
            if (Talkback.IsAudible) { if (_segmenter.InSpeech) _segmenter.Reset(); return; }
            _segmenter.Push(frame, rms);
        }
    }

    private void OnSpeechChanged(bool speaking)
    {
        if (speaking) Interlocked.Increment(ref _phraseId);
        if (State != ListeningState.Listening) return;
        if (speaking) Show(AssistantPhase.Hearing);
        else if (!_busy) Show(AssistantPhase.Listening);
        KeepAwake();
    }

    private void OnPhrase(SpeechPhrase phrase, bool opening)
    {
        long id = Interlocked.Read(ref _phraseId);
        // Woken by the opening of this same sentence: it still has to go through the wake path as a whole.
        bool asleep = State == ListeningState.Standby || Interlocked.Read(ref _wokenId) == id;
        if (opening && State != ListeningState.Standby) return;
        if (!asleep && State != ListeningState.Listening) return;
        if (Interlocked.Increment(ref _waiting) > MaxWaitingPhrases) { Interlocked.Decrement(ref _waiting); return; }
        _phrases.Writer.TryWrite(new HeardPhrase(id, phrase, opening, asleep));
    }

    private async Task ProcessPhrasesAsync()
    {
        try
        {
            await foreach (var phrase in _phrases.Reader.ReadAllAsync(_quit.Token))
            {
                _busy = true;
                try { await HandlePhraseAsync(phrase); }
                catch (InputBlockedException ex) { Show(AssistantPhase.Problem, View.Heard, ex.Message); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    RecognitionLog.Write($"error: {ex}");
                    Show(AssistantPhase.Problem, View.Heard, ex.Message);
                }
                finally
                {
                    Interlocked.Decrement(ref _waiting);
                    _busy = false;
                    KeepAwake();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task HandlePhraseAsync(HeardPhrase phrase)
    {
        if (!phrase.WasAsleep)
        {
            await RecogniseAndActAsync(phrase.Audio, afterWake: false);
            return;
        }

        if (phrase.IsOpening)
        {
            _openingCheckedId = phrase.Id;
            if (_wakeGate.ShouldCheck(phrase.Audio, Environment.TickCount64) && await HeardWakePhraseAsync(phrase.Audio, strict: true))
            {
                // Light up while the rest of the sentence is still being spoken.
                Interlocked.Exchange(ref _wokenId, phrase.Id);
                Wake(chime: false);
            }
            return;
        }

        bool woken = _wokenId == phrase.Id;
        // "Hey Pilot" on its own or with a short command is almost always meant, so a brief phrase gets the easier test,
        // even when its opening was already turned down as the start of something longer.
        bool brief = phrase.Audio.DurationMs <= WakeGate.BriefMs;
        if (!woken && (brief || _openingCheckedId != phrase.Id))
            woken = _wakeGate.ShouldCheck(phrase.Audio, Environment.TickCount64) && await HeardWakePhraseAsync(phrase.Audio, strict: !brief);
        if (!woken) return;

        // "Hey Pilot, open Chrome": only the part after the wake phrase goes to recognition, so a badly heard name can
        // not spoil the command. Without a known end (the user's own wake phrase) the text decides what belongs to what.
        bool cut = _wakeEndMs > 0;
        var command = cut ? phrase.Audio.After(_wakeEndMs) : phrase.Audio;
        bool alone = command.VoicedMs < (cut ? 250 : 1150);
        Wake(chime: alone);
        if (!alone) await RecogniseAndActAsync(command, afterWake: !cut);
    }

    private async Task<bool> HeardWakePhraseAsync(SpeechPhrase phrase, bool strict)
    {
        var result = await Worker.CheckWakeAsync(WakeGate.Opening(phrase), WakePhrases(Config), strict, Math.Min(2, Plan.RecognitionThreads));
        RecognitionLog.Write($"wake check: {(result.Heard ? "yes" : "no")} \"{result.Phrase}\" {result.Score:0.00} {result.LatencyMs}ms");
        if (result.Heard) _wakeEndMs = result.EndMs;
        return result.Heard;
    }

    /// <summary>The wake phrases with the language each one is spoken in.</summary>
    public static List<(string Text, string Lang)> WakePhrases(AppConfig config)
    {
        var phrases = (config.WakePhrases ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (phrases.Count == 0) phrases.Add("hey pilot");
        string other = config.EffectiveAutoLanguages[0];
        return phrases.Select(p => (p.Trim(), SpeechText.GuessEnglishOrSlovenian(p) ?? other)).ToList();
    }

    /// <summary>The wake phrase to show, in the language of the interface: "Hey Pilot" or "Zbudi se".</summary>
    public static string PreferredWakePhrase(AppConfig config)
    {
        var phrases = WakePhrases(config);
        string phrase = phrases.FirstOrDefault(p => p.Lang == UiText.Language).Text ?? phrases[0].Text;
        return phrase.Equals("hey pilot", StringComparison.OrdinalIgnoreCase) ? "Hey Pilot" : char.ToUpper(phrase[0]) + phrase[1..];
    }

    private async Task RecogniseAndActAsync(SpeechPhrase audio, bool afterWake)
    {
        var clock = Stopwatch.StartNew();
        Show(AssistantPhase.Working);
        var heard = await Worker.TranscribeAsync(audio.Samples, Config, Plan.RecognitionThreads);
        _modelReady = true;
        _loadedThreads = Plan.RecognitionThreads;
        RecognitionLog.Write($"heard [{heard.Language}] {clock.ElapsedMilliseconds}ms {heard.DurationSeconds:0.0}s " +
                             $"nospeech={heard.NoSpeechProbability:0.00} logprob={heard.AverageLogProbability:0.00} raw=\"{heard.RawText}\" text=\"{heard.Text}\"");

        if (heard.IsNoise || string.IsNullOrWhiteSpace(heard.Text)) { ShowResting(); return; }

        var focus = Os.InspectFocusContext();
        string text = heard.Text;
        if (!afterWake)
        {
            // Unclear short command: let the audio decide between the closest known commands.
            text = await CommandRescorer.ImproveAsync(Worker, text, Config, focus.IsTextInputFocused,
                name => Os.FindBestMatchingApp(name, allowSoundAlike: true) != null);
        }

        if (Config.Language == "auto" && Config.LastDetectedLanguage != heard.Language)
        {
            Config.LastDetectedLanguage = heard.Language;
            Config.Save(AppPaths.Config);
        }
        await ActAsync(text, afterWake ? ListeningState.Standby : ListeningState.Listening, focus, (int)clock.ElapsedMilliseconds);
    }

    #endregion

    #region Acting

    /// <summary>Runs a typed command from the "Try it" box as if it had been spoken.</summary>
    public Task RunTypedCommandAsync(string text) => Task.Run(async () =>
    {
        _busy = true;
        try { await ActAsync(text, ListeningState.Listening, Os.InspectFocusContext(), 0); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Show(AssistantPhase.Problem, text, ex.Message); }
        finally { _busy = false; }
    });

    private async Task ActAsync(string text, ListeningState asState, FocusContextInfo focus, int latencyMs)
    {
        Os.TakeUndo();
        IntPtr windowBefore = NativeOsController.GetForegroundWindow();
        var decision = Brain.ProcessUtterance(text, asState, Config, focus);
        RecognitionLog.Write($"  → {decision.ActionCategory}: {decision.StatusFeedback}");
        _undo = Os.TakeUndo();

        if (decision.NewContextMode is { } mode) { Config.ContextMode = mode; SaveConfig(); }
        else if (decision.ConfigUpdated) { SaveConfig(); AppsChanged?.Invoke(); }

        if (decision.ActionCategory == "StandbyIgnored") { ShowResting(); return; }
        RequestOverlay(decision.OverlayChange);

        bool justWoke = decision.ActionCategory == "Wake";
        if (justWoke) ShowResting();
        else Show(decision.Handled ? AssistantPhase.Done : AssistantPhase.NotUnderstood, text, decision.StatusFeedback, _undo != null);
        ActivityLogged?.Invoke(text, decision.StatusFeedback, latencyMs);

        // Answers are spoken even when confirmations are off: they are the result, not a receipt.
        bool isAnswer = decision.ActionCategory == "Assistant";
        if (!justWoke && (Config.TalkbackEnabled || isAnswer) && !string.IsNullOrWhiteSpace(decision.TalkbackText))
            Speak(decision.TalkbackText, decision.TalkbackLanguage ?? Config.ReplyLanguage);

        if (decision.NewListeningState == ListeningState.Standby) { Sleep(); return; }
        if (decision.FollowUpUtterances is not { Count: > 0 } steps) return;

        bool opened = decision.FollowUpDelayMs > 1000;
        foreach (string step in steps)
        {
            if (opened) await Os.WaitForNewWindowAsync(windowBefore, TimeSpan.FromSeconds(6));
            else await Task.Delay(400);
            if (State == ListeningState.Off) return;
            windowBefore = NativeOsController.GetForegroundWindow();
            await ActAsync(step, ListeningState.Listening, Os.InspectFocusContext(), 0);
            opened = SmartVoiceBrain.OpensSomething(step);
        }
    }

    public void Undo()
    {
        var step = Interlocked.Exchange(ref _undo, null);
        if (step == null) return;
        _ = Task.Run(() =>
        {
            bool done = step.Run();
            Show(done ? AssistantPhase.Done : AssistantPhase.NotUnderstood, message: done ? "Undone" : "That can no longer be undone");
            KeepAwake();
        });
    }

    public void RequestOverlay(OverlayRequest request)
    {
        if (request == OverlayRequest.None) return;
        var badges = request == OverlayRequest.ShowNumbers ? Os.ScanClickableElements() : [];
        Brain.IsNumbersOverlayVisible = request == OverlayRequest.ShowNumbers;
        Brain.IsGridOverlayVisible = request == OverlayRequest.ShowGrid;
        OverlayRequested?.Invoke(request, badges);
    }

    /// <summary>Shows or hides an overlay from a button or shortcut, then listens for the number.</summary>
    public void ToggleOverlay(OverlayRequest request) => Task.Run(() =>
    {
        bool visible = request == OverlayRequest.ShowNumbers ? Brain.IsNumbersOverlayVisible : Brain.IsGridOverlayVisible;
        if (visible) { RequestOverlay(OverlayRequest.HideAll); return; }
        Os.InspectFocusContext();
        RequestOverlay(request);
        Wake(chime: false);
    });

    public void Speak(string text, string language)
    {
        var voice = Config.GetActiveVoice();
        if (!string.IsNullOrWhiteSpace(voice.PrefixPhrase)) text = $"{voice.PrefixPhrase.Trim()} {text}";
        _ = Talkback.SpeakAsync(text, voice, language, Config, Plan.UseNeuralVoice);
    }

    private void OnAnnounce(string text, string language, bool urgent)
    {
        Show(AssistantPhase.Done, message: text);
        ActivityLogged?.Invoke(urgent ? "⏰" : "", text, 0);
        _ = Task.Run(async () =>
        {
            if (urgent)
            {
                AlertRaised?.Invoke(text);
                for (int i = 0; i < 3; i++) { Talkback.PlayChime(waking: true); await Task.Delay(700); }
            }
            Speak(text, language);
        });
    }

    #endregion

    #region What the pill shows

    /// <summary>Back to the quiet state for the current mode.</summary>
    public void ShowResting()
    {
        if (Microphone.Status is MicrophoneStatus.NoDevice && State != ListeningState.Off) return;
        Show(State switch
        {
            ListeningState.Listening => AssistantPhase.Listening,
            ListeningState.Standby => AssistantPhase.Sleeping,
            _ => AssistantPhase.MicOff,
        });
    }

    /// <summary>For screenshots: a sample laptop instead of the build machine.</summary>
    internal void ShowSample(MachineState machine, List<DiscoveredApp> apps)
    {
        Machine = machine;
        Plan = PowerPlan.For(machine);
        State = ListeningState.Standby;
        View = new AssistantView(AssistantPhase.Sleeping);
        Worker.SampleMemoryMb = 180; // measured while it waits for the wake phrase
        Os.UseApps(apps);
    }

    private void Show(AssistantPhase phase, string heard = "", string message = "", bool canUndo = false, int percent = 0)
    {
        var view = new AssistantView(phase, heard, message, canUndo, percent);
        if (view == View) return;
        View = view;
        ViewChanged?.Invoke(view);
    }

    #endregion

    public void Dispose()
    {
        _quit.Cancel();
        _phrases.Writer.TryComplete();
        Watcher.Dispose();
        _sleepTimer.Dispose();
        _unloadTimer.Dispose();
        Microphone.Dispose();
        Brain.Skills.Dispose();
        Worker.Dispose();
    }
}
