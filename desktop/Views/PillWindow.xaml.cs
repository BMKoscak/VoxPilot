using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;
using Screen = System.Windows.Forms.Screen;

namespace VoxPilot.Views;

/// <summary>
/// The small always-on-top pill. It never takes the keyboard focus, takes no space from other windows, grows while
/// VoxPilot listens or answers, and keeps its place relative to the screen when a laptop is docked or rescaled.
/// </summary>
public partial class PillWindow : Window
{
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativeOsController.POINT p, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeOsController.RECT r);

    private const int WM_HOTKEY = 0x0312, WM_DPICHANGED = 0x02E0, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    private const uint SWP_NOSIZE = 1, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
    private const int HotkeyListen = 101, HotkeyDictate = 102, HotkeyNumbers = 103;
    private const uint ModNoRepeat = 0x4000;
    private const double MaxTextWidth = 470, StageMargin = 16;

    private readonly AssistantHost _host;
    private readonly DispatcherTimer _calmDown, _holdPoll, _fullScreenCheck;
    private readonly Rectangle[] _bars;
    private IntPtr _hwnd;
    private AssistantView _view = new(AssistantPhase.Preparing);
    private long _lastLevelTick, _hotkeyDownTick;
    private int _hotkeyKey;
    private Point? _pressedAt;
    private (int X, int Y) _dragOffset;
    private bool _dragging, _hiddenByUser, _hiddenByFullScreen;

    public event Action? SettingsRequested;
    public event Action? MenuRequested;

    /// <summary>Shortcuts another app already owns, shown in Settings.</summary>
    public List<string> TakenHotkeys { get; } = [];

    public PillWindow(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        _bars = Bars.Children.OfType<Rectangle>().ToArray();

        _calmDown = new DispatcherTimer();
        _calmDown.Tick += (_, _) => { _calmDown.Stop(); if (Pill.IsMouseOver) _calmDown.Start(); else _host.ShowResting(); };
        _holdPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _holdPoll.Tick += (_, _) => PollHeldHotkey();
        _fullScreenCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _fullScreenCheck.Tick += (_, _) => UpdateVisibility();

        Pill.MouseEnter += (_, _) => Render(animate: true);
        Pill.MouseLeave += (_, _) => Render(animate: true);
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => { Render(animate: false); Place(); _fullScreenCheck.Start(); };
        Closed += (_, _) =>
        {
            foreach (var timer in new[] { _calmDown, _holdPoll, _fullScreenCheck }) timer.Stop();
            foreach (int id in new[] { HotkeyListen, HotkeyDictate, HotkeyNumbers }) NativeOsController.UnregisterHotKey(_hwnd, id);
            UiText.LanguageChanged -= OnLanguage;
        };

        _host.ViewChanged += v => Dispatcher.BeginInvoke(() => OnView(v));
        _host.LevelChanged += OnLevel;
        _host.ConfigChanged += () => Dispatcher.BeginInvoke(() => { RegisterHotkeys(); Render(animate: false); Place(); });
        _host.Watcher.DisplayChanged += () => Dispatcher.BeginInvoke(Place);
        UiText.LanguageChanged += OnLanguage;
    }

    private void OnLanguage() => Render(animate: false);

    #region Window plumbing, shortcuts, position

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _host.Os.MakeWindowNonActivating(_hwnd);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        RegisterHotkeys();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        _host.Watcher.OnWindowMessage(msg, wParam);
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return MA_NOACTIVATE;
            case WM_DPICHANGED:
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
                break;
            case WM_HOTKEY:
                handled = true;
                OnHotkey(wParam.ToInt32());
                break;
        }
        return IntPtr.Zero;
    }

    private void RegisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        TakenHotkeys.Clear();
        foreach (var (id, text) in new[] { (HotkeyListen, _host.Config.ListenHotkey), (HotkeyDictate, _host.Config.DictationHotkey), (HotkeyNumbers, _host.Config.NumbersHotkey) })
        {
            NativeOsController.UnregisterHotKey(_hwnd, id);
            if (!HotkeySpec.TryParse(text, out var key)) continue;
            if (!NativeOsController.RegisterHotKey(_hwnd, id, key.Modifiers | ModNoRepeat, key.VirtualKey)) TakenHotkeys.Add(text);
            else if (id == HotkeyListen) _hotkeyKey = (int)key.VirtualKey;
        }
    }

    private void OnHotkey(int id)
    {
        ShowPill();
        if (id == HotkeyDictate) _host.ToggleDictation();
        else if (id == HotkeyNumbers) _host.ToggleOverlay(OverlayRequest.ShowNumbers);
        else if (_host.HotkeyDown())
        {
            _hotkeyDownTick = Environment.TickCount64;
            _holdPoll.Start();
        }
    }

    /// <summary>RegisterHotKey does not report key-up, which push-to-talk needs.</summary>
    private void PollHeldHotkey()
    {
        if ((GetAsyncKeyState(_hotkeyKey) & 0x8000) != 0) return;
        _holdPoll.Stop();
        _host.HotkeyUp((int)(Environment.TickCount64 - _hotkeyDownTick));
    }

    private static PixelRect ToPixels(System.Drawing.Rectangle r) => new(r.Left, r.Top, r.Width, r.Height);

    private static double ScaleOf(Screen screen)
    {
        var center = new NativeOsController.POINT { X = screen.Bounds.Left + screen.Bounds.Width / 2, Y = screen.Bounds.Top + screen.Bounds.Height / 2 };
        return GetDpiForMonitor(MonitorFromPoint(center, 2), 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
    }

    /// <summary>Puts the pill back where the user wants it on a display that exists.</summary>
    public void Place()
    {
        if (_hwnd == IntPtr.Zero || _dragging) return;
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _host.Config.PillScreen) ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        double scale = ScaleOf(screen);
        var anchor = new PillAnchor(_host.Config.PillEdge, _host.Config.PillAlong);

        // The window is larger than the pill. Line the pill up with the edge it is anchored to, so it grows inwards.
        bool top = anchor.Edge == PillEdge.Top;
        Body.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Body.HorizontalAlignment = anchor.Along < 0.25 ? HorizontalAlignment.Left : anchor.Along > 0.75 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        int w = (int)Math.Round(Width * scale), h = (int)Math.Round(Height * scale);
        var (x, y) = anchor.Place(ToPixels(screen.WorkingArea), w, h, 0);
        SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public void ShowPill()
    {
        _hiddenByUser = false;
        UpdateVisibility();
    }

    public void HidePill()
    {
        _hiddenByUser = true;
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        // Stay out of films, games and presentations, but show up when VoxPilot is being used.
        _hiddenByFullScreen = _host.Config.HideInFullScreen && _host.State != ListeningState.Listening && NativeOsController.IsFullScreenAppActive();
        bool show = !_hiddenByUser && !_hiddenByFullScreen;
        if (show == IsVisible) return;
        if (show) { Show(); Place(); } else Hide();
    }

    #endregion

    #region Mouse: click to wake, drag to move

    private void Pill_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindButton(d)) return;
        _pressedAt = PointToScreen(e.GetPosition(this));
        GetWindowRect(_hwnd, out var r);
        _dragOffset = ((int)_pressedAt.Value.X - r.Left, (int)_pressedAt.Value.Y - r.Top);
        Pill.CaptureMouse();
    }

    private static bool FindButton(DependencyObject? d)
    {
        for (; d != null && d is not Window; d = VisualTreeHelper.GetParent(d))
            if (d is Button) return true;
        return false;
    }

    private void Pill_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var now = PointToScreen(e.GetPosition(this));
        if (!_dragging && (now - start).Length < 6) return;
        _dragging = true;
        SetWindowPos(_hwnd, IntPtr.Zero, (int)now.X - _dragOffset.X, (int)now.Y - _dragOffset.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private void Pill_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedAt == null) return;
        _pressedAt = null;
        Pill.ReleaseMouseCapture();
        if (!_dragging)
        {
            if (_host.State == ListeningState.Listening && _host.Config.ListenMode != ListenMode.Always) _host.Sleep();
            else if (_host.State == ListeningState.Listening) _host.SetMuted(true);
            else _host.Wake();
            return;
        }

        _dragging = false;
        GetWindowRect(_hwnd, out var r);
        var window = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var screen = Screen.FromPoint(new System.Drawing.Point(window.CenterX, window.CenterY));
        var anchor = PillAnchor.FromDrop(ToPixels(screen.WorkingArea), window);
        _host.Config.PillEdge = anchor.Edge;
        _host.Config.PillAlong = anchor.Along;
        _host.Config.PillScreen = screen.DeviceName;
        _host.Config.Save(AppPaths.Config);
        Place();
    }

    private void Pill_RightClick(object sender, MouseButtonEventArgs e) => MenuRequested?.Invoke();
    private void Numbers_Click(object sender, RoutedEventArgs e) => _host.ToggleOverlay(OverlayRequest.ShowNumbers);
    private void Grid_Click(object sender, RoutedEventArgs e) => _host.ToggleOverlay(OverlayRequest.ShowGrid);
    private void Mute_Click(object sender, RoutedEventArgs e) => _host.SetMuted(!_host.Muted);
    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void Undo_Click(object sender, RoutedEventArgs e) => _host.Undo();

    #endregion

    #region Drawing

    private void OnView(AssistantView view)
    {
        _view = view;
        _calmDown.Stop();
        double seconds = view.Phase switch
        {
            AssistantPhase.Done when view.Heard.Length == 0 && view.Message.Length > 60 => 12, // reminders and weather
            AssistantPhase.Done => view.CanUndo ? 7 : 4,
            AssistantPhase.NotUnderstood => 6,
            AssistantPhase.Problem => 12,
            _ => 0,
        };
        if (seconds > 0) { _calmDown.Interval = TimeSpan.FromSeconds(seconds); _calmDown.Start(); }
        if (_hiddenByFullScreen && _host.State == ListeningState.Listening) UpdateVisibility();
        Render(animate: true);
    }

    /// <summary>Called on the audio thread. Ignored unless someone could see the bars.</summary>
    private void OnLevel(double level, double gate)
    {
        if (_view.Phase is not (AssistantPhase.Listening or AssistantPhase.Hearing)) return;
        long now = Environment.TickCount64;
        if (now - _lastLevelTick < _host.Plan.WaveformIntervalMs) return;
        _lastLevelTick = now;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => DrawBars(level));
    }

    private void DrawBars(double level)
    {
        ReadOnlySpan<double> shape = [0.55, 0.85, 1.0, 0.8, 0.5];
        double wobble = Environment.TickCount64 / 90.0;
        for (int i = 0; i < _bars.Length; i++)
        {
            double h = 4 + 14 * Math.Sqrt(level) * shape[i] * (0.75 + 0.25 * Math.Sin(wobble + i * 1.7));
            _bars[i].Height = Math.Round(Math.Clamp(h, 4, 18));
        }
    }

    private string WakeHint() => _host.Config.ListenMode == ListenMode.WakePhrase
        ? $"“{Capitalize(PreferredWakePhrase())}”"
        : _host.Config.ListenHotkey;

    private string PreferredWakePhrase()
    {
        var phrases = AssistantHost.WakePhrases(_host.Config);
        string lang = UiText.Language;
        return phrases.FirstOrDefault(p => p.Lang == lang).Text ?? phrases[0].Text;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

    private void Render(bool animate)
    {
        var v = _view;
        bool hover = Pill.IsMouseOver && v.Phase is AssistantPhase.Sleeping or AssistantPhase.MicOff or AssistantPhase.Listening && Pill.IsMouseOver;
        string message = UiText.Status(v.Message);

        var (glyph, badge, ink, headline) = v.Phase switch
        {
            AssistantPhase.Preparing => ("\uE896", "SubtleHover", "Text", message.Length > 0 ? message : UiText.T("Starting")),
            AssistantPhase.Sleeping => ("\uE720", "SubtleHover", "Text2", hover ? UiText.T("Sleeping") : WakeHint()),
            AssistantPhase.MicOff => ("\uF781", "SubtleHover", "Text2", hover ? UiText.T("Microphone off") : _host.Config.ListenMode == ListenMode.PushToTalk && !_host.Muted ? _host.Config.ListenHotkey : UiText.T("Microphone off")),
            AssistantPhase.Listening => ("", "Accent", "OnAccent", _host.Config.ContextMode == ContextMode.DictationOnly ? UiText.T("Dictating") : UiText.T("Listening")),
            AssistantPhase.Hearing => ("", "Accent", "OnAccent", _host.Config.ContextMode == ContextMode.DictationOnly ? UiText.T("Dictating") : UiText.T("Listening")),
            AssistantPhase.Working => ("", "Accent", "OnAccent", v.Heard.Length > 0 ? $"“{v.Heard}”" : UiText.T("One moment")),
            AssistantPhase.Done => ("\uE73E", "Good", "OnStatus", v.Heard.Length > 0 ? $"“{v.Heard}”" : message),
            AssistantPhase.NotUnderstood => ("\uE9CE", "Warn", "OnStatus", v.Heard.Length > 0 ? $"“{v.Heard}”" : message),
            _ => ("\uE7BA", "Warn", "OnStatus", v.Heard.Length > 0 ? $"“{v.Heard}”" : UiText.T("Needs your attention")),
        };

        Glyph.Text = glyph;
        Glyph.SetResourceReference(TextBlock.ForegroundProperty, ink);
        Badge.SetResourceReference(Border.BackgroundProperty, badge);
        bool bars = v.Phase is AssistantPhase.Listening or AssistantPhase.Hearing;
        Bars.Visibility = bars ? Visibility.Visible : Visibility.Collapsed;
        if (bars) DrawBars(0);

        bool working = v.Phase == AssistantPhase.Working;
        if (working != (Dots.Visibility == Visibility.Visible))
        {
            Dots.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            var story = (Storyboard)Resources["DotsStoryboard"];
            if (working && _host.Plan.Animations) story.Begin(this, true); else story.Remove(this);
        }

        Headline.Text = headline;
        Headline.SetResourceReference(TextBlock.ForegroundProperty, v.Phase is AssistantPhase.Sleeping or AssistantPhase.MicOff ? "Text2" : "Text");

        bool detail = v.Phase is AssistantPhase.Done or AssistantPhase.NotUnderstood or AssistantPhase.Problem && message.Length > 0 && headline != message
                      || v.Phase == AssistantPhase.Preparing && v.Percent > 0;
        string hint = v.Phase == AssistantPhase.NotUnderstood && v.Heard.Length > 0 ? " " + UiText.T("Try “Open Chrome” or “Show numbers”.") : "";
        Message.Text = v.Phase == AssistantPhase.Preparing ? $"{v.Percent}%" : message + hint;
        Progress.Visibility = v.Phase == AssistantPhase.Preparing && v.Percent > 0 ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = v.Percent;
        UndoButton.Visibility = v.CanUndo && v.Phase == AssistantPhase.Done ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        Actions.Visibility = hover ? Visibility.Visible : Visibility.Collapsed;
        MuteButton.Content = _host.Muted ? "\uF781" : "\uE720";

        Resize(detail, animate && _host.Plan.Animations && IsLoaded);
        System.Windows.Automation.AutomationProperties.SetName(this, $"VoxPilot: {headline}. {Message.Text}");
    }

    /// <summary>Animates from the current size to the one the new content needs.</summary>
    private void Resize(bool expanded, bool animate)
    {
        double max = Math.Min(MaxTextWidth, Width - 2 * StageMargin);
        Inner.Measure(new Size(max, double.PositiveInfinity));
        double width = Math.Clamp(Math.Ceiling(Inner.DesiredSize.Width) + 4, expanded ? 320 : 96, max);
        Inner.Measure(new Size(width, double.PositiveInfinity));
        double height = Math.Max(40, Math.Ceiling(Inner.DesiredSize.Height) + 2);

        foreach (var (property, target) in new[] { (WidthProperty, width), (HeightProperty, height) })
        {
            double from = property == WidthProperty ? Pill.ActualWidth : Pill.ActualHeight;
            if (!animate || Math.Abs(from - target) < 1)
            {
                Pill.BeginAnimation(property, null);
                Pill.SetValue(property, target);
                continue;
            }
            Pill.BeginAnimation(property, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
    }

    /// <summary>For screenshots: shows a state without an assistant behind it.</summary>
    internal void Preview(AssistantView view, double level = 0)
    {
        _view = view;
        Render(animate: false);
        if (level > 0) DrawBars(level);
        UpdateLayout();
    }

    internal FrameworkElement PreviewRoot => Stage;

    #endregion
}
