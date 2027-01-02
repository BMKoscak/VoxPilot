using System.Windows;
using System.Windows.Controls;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class ListeningPage : UserControl, ISettingsPage
{
    // The slider is logarithmic: 0 = only loud speech (0.06), 100 = a whisper (0.004).
    private const double LoudGate = 0.06, QuietGate = 0.004;

    private readonly AssistantHost _host;
    private bool _loading = true;
    private long _lastLevel;

    public ListeningPage(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        Load();
    }

    private AppConfig Config => _host.Config;

    public void OnShown()
    {
        _host.LevelChanged += OnLevel;
        _host.ConfigChanged += OnConfig;
    }

    public void OnHidden()
    {
        _host.LevelChanged -= OnLevel;
        _host.ConfigChanged -= OnConfig;
        SavePhrases();
    }

    private void OnConfig() => Dispatcher.BeginInvoke(() => { _loading = true; LoadMicrophones(); _loading = false; });

    private void Load()
    {
        _loading = true;
        ModeWake.IsChecked = Config.ListenMode == ListenMode.WakePhrase;
        ModePush.IsChecked = Config.ListenMode == ListenMode.PushToTalk;
        ModeAlways.IsChecked = Config.ListenMode == ListenMode.Always;
        WakeBox.Text = string.Join(", ", Config.WakePhrases);
        SleepBox.Text = string.Join(", ", Config.StandbyPhrases);

        foreach (int s in new[] { 0, 5, 10, 15, 30, 60 })
            AwakeBox.Items.Add(new ComboBoxItem { Tag = s, Content = s == 0 ? UiText.T("Automatic") : string.Format(UiText.T("{0} seconds"), s) });
        AwakeBox.SelectedIndex = Math.Max(0, AwakeBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (int)i.Tag == Config.AwakeSeconds));
        AwakeRow.Hint = UiText.T("Say the next command without repeating the wake phrase. Automatic is shorter on battery.");

        BluetoothSwitch.IsChecked = Config.AvoidBluetoothMic;
        SensitivitySlider.Value = 100 * Math.Log(LoudGate / Math.Clamp(Config.VadThreshold, QuietGate, LoudGate)) / Math.Log(LoudGate / QuietGate);
        PauseSlider.Value = Config.SilenceHoldMs;
        ShowPause();
        LoadMicrophones();
        _loading = false;
    }

    private void LoadMicrophones()
    {
        MicBox.Items.Clear();
        MicBox.Items.Add(new ComboBoxItem { Content = UiText.T("Automatic"), Tag = "" });
        var devices = MicrophoneService.ListDevices();
        foreach (var d in devices) MicBox.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Name });
        int index = devices.FindIndex(d => Core.MicrophonePicker.SameName(d.Name, Config.MicrophoneName));
        MicBox.SelectedIndex = index + 1;
        string active = _host.Microphone.ActiveDevice;
        MicHint.Text = devices.Count == 0 ? UiText.T("No microphone found. Connect one and it starts by itself.")
            : active.Length > 0 ? string.Format(UiText.T("In use: {0}"), active)
            : UiText.T("The microphone is off right now.");
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.SetListenMode(sender == ModePush ? ListenMode.PushToTalk : sender == ModeAlways ? ListenMode.Always : ListenMode.WakePhrase);
    }

    private void Phrases_LostFocus(object sender, RoutedEventArgs e) => SavePhrases();

    private void SavePhrases()
    {
        var wake = Split(WakeBox.Text);
        var sleep = Split(SleepBox.Text);
        if (wake.Count == 0) { wake = ["hey pilot"]; WakeBox.Text = "hey pilot"; }
        if (wake.SequenceEqual(Config.WakePhrases) && sleep.SequenceEqual(Config.StandbyPhrases)) return;
        Config.WakePhrases = wake;
        Config.StandbyPhrases = sleep;
        _host.SaveConfig();
    }

    private static List<string> Split(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.ToLowerInvariant()).Distinct().ToList();

    private void Awake_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AwakeBox.SelectedItem is not ComboBoxItem { Tag: int seconds }) return;
        Config.AwakeSeconds = seconds;
        _host.SaveConfig();
    }

    private void Mic_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedItem is not ComboBoxItem { Tag: string name }) return;
        Config.MicrophoneName = name;
        _host.SaveConfig();
    }

    private void Bluetooth_Click(object sender, RoutedEventArgs e)
    {
        Config.AvoidBluetoothMic = BluetoothSwitch.IsChecked == true;
        _host.SaveConfig();
    }

    private void Sensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        Config.VadThreshold = Math.Round(LoudGate * Math.Pow(QuietGate / LoudGate, SensitivitySlider.Value / 100), 4);
        _host.SaveConfig();
    }

    private void Pause_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        Config.SilenceHoldMs = (int)PauseSlider.Value;
        ShowPause();
        _host.SaveConfig();
    }

    private void ShowPause() =>
        PauseRow.Hint = string.Format(UiText.T("{0:0.0} seconds. Shorter reacts faster, longer suits slow speakers."), Config.SilenceHoldMs / 1000.0);

    private void OnLevel(double level, double gate)
    {
        long now = Environment.TickCount64;
        if (now - _lastLevel < 70) return;
        _lastLevel = now;
        Dispatcher.BeginInvoke(() =>
        {
            Meter.Value = Math.Sqrt(level) * 100;
            Canvas.SetLeft(GateMark, Math.Sqrt(gate) * Math.Max(0, Meter.ActualWidth));
        });
    }
}
