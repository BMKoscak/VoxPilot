using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public sealed record ActivityItem(string Heard, string Done, string Time);

public partial class HomePage : UserControl, ISettingsPage
{
    /// <summary>Kept in memory only, and shared so it survives switching pages.</summary>
    internal static readonly ObservableCollection<ActivityItem> Activity = [];

    private readonly AssistantHost _host;
    private readonly SettingsWindow _window;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(3) };
    private long _lastLevel;

    public HomePage(AssistantHost host, SettingsWindow window)
    {
        _host = host;
        _window = window;
        InitializeComponent();
        History.ItemsSource = Activity;
        _refresh.Tick += (_, _) => RefreshNumbers();
    }

    public void OnShown()
    {
        _host.ViewChanged += OnView;
        _host.LevelChanged += OnLevel;
        _host.PlanChanged += OnPlan;
        Activity.CollectionChanged += OnActivity;
        _refresh.Start();
        RefreshState();
        RefreshNumbers();
        OnActivity(null, null);
    }

    public void OnHidden()
    {
        _host.ViewChanged -= OnView;
        _host.LevelChanged -= OnLevel;
        _host.PlanChanged -= OnPlan;
        Activity.CollectionChanged -= OnActivity;
        _refresh.Stop();
    }

    /// <summary>Called once at startup; remembers the last few phrases for this page.</summary>
    public static void TrackActivity(AssistantHost host, Dispatcher dispatcher) =>
        host.ActivityLogged += (heard, done, ms) => dispatcher.BeginInvoke(() =>
        {
            string time = ms > 0 ? $"{DateTime.Now:t} · {ms / 1000.0:0.0} s" : $"{DateTime.Now:t}";
            Activity.Insert(0, new ActivityItem(heard.Length > 0 ? heard : "VoxPilot", UiText.Status(done), time));
            while (Activity.Count > 25) Activity.RemoveAt(Activity.Count - 1);
        });

    private void OnActivity(object? sender, EventArgs? e) =>
        NoHistory.Visibility = Activity.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnView(AssistantView view) => Dispatcher.BeginInvoke(RefreshState);
    private void OnPlan() => Dispatcher.BeginInvoke(RefreshNumbers);

    private void OnLevel(double level, double gate)
    {
        long now = Environment.TickCount64;
        if (now - _lastLevel < 90) return;
        _lastLevel = now;
        Dispatcher.BeginInvoke(() => Level.Value = Math.Sqrt(level) * 100);
    }

    private void RefreshState()
    {
        bool awake = _host.State == ListeningState.Listening;
        string wake = AssistantHost.WakePhrases(_host.Config).FirstOrDefault(p => p.Lang == UiText.Language).Text
                      ?? AssistantHost.WakePhrases(_host.Config)[0].Text;
        (StateTitle.Text, StateHint.Text) = _host.State switch
        {
            _ when _host.View.Phase == AssistantPhase.Problem => (UiText.T("Needs your attention"), UiText.Status(_host.View.Message)),
            _ when _host.View.Phase == AssistantPhase.Preparing => (UiText.T("Getting ready"), _host.View.Percent > 0 ? $"{UiText.Status(_host.View.Message)} ({_host.View.Percent}%)" : UiText.Status(_host.View.Message)),
            ListeningState.Listening => (UiText.T("Listening"), UiText.T("Say what you want to do.")),
            ListeningState.Standby => (UiText.T("Sleeping"), string.Format(UiText.T("Say “{0}” or press {1}."), wake, _host.Config.ListenHotkey)),
            _ => (UiText.T("Microphone off"), string.Format(UiText.T("Press {0} to talk."), _host.Config.ListenHotkey)),
        };
        StateBadge.SetResourceReference(Border.BackgroundProperty, awake ? "Accent" : "SubtleHover");
        StateIcon.SetResourceReference(TextBlock.ForegroundProperty, awake ? "OnAccent" : "Text");
        StateIcon.Text = _host.State == ListeningState.Off ? "\uF781" : "\uE720";
        ListenButton.Content = UiText.T(awake ? "Stop listening" : "Listen now");
        if (_host.State == ListeningState.Off) Level.Value = 0;
    }

    private void RefreshNumbers()
    {
        var m = _host.Machine;
        string source = !m.HasBattery ? UiText.T("Plugged in, no battery")
            : m.OnBattery ? string.Format(UiText.T("On battery, {0}%"), m.BatteryPercent)
            : string.Format(UiText.T("Charging or full, {0}%"), m.BatteryPercent);
        string tier = _host.Plan.Tier switch
        {
            PowerTier.Full => UiText.T("full speed"),
            PowerTier.Balanced => UiText.T("saving power"),
            _ => UiText.T("saving as much as possible"),
        };
        PowerRow.Hint = $"{source} · {tier} · {string.Format(UiText.T("{0} processor threads"), _host.Plan.RecognitionThreads)}";
        ModelRow.Hint = SpeechPage.ModelName(_host.Config.ModelId);
        var (total, free, _, app) = _host.Os.GetMemoryTelemetry();
        MemoryRow.Hint = string.Format(UiText.T("VoxPilot uses {0} MB. {1:0.0} of {2:0.0} GB free."), app + _host.Worker.MemoryMb, free / 1024.0, total / 1024.0);
    }

    private void Listen_Click(object sender, RoutedEventArgs e)
    {
        if (_host.State == ListeningState.Listening) _host.Sleep(); else _host.Wake();
    }

    private void ChangeModel_Click(object sender, RoutedEventArgs e) => _window.Open(SettingsPage.Speech);

    private void TryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Try_Click(sender, e);
    }

    private void Try_Click(object sender, RoutedEventArgs e)
    {
        string text = TryBox.Text.Trim();
        if (text.Length == 0) return;
        TryBox.Clear();
        _ = _host.RunTypedCommandAsync(text);
    }
}
