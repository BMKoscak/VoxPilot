using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class RepliesPage : UserControl, ISettingsPage
{
    private readonly AssistantHost _host;
    private bool _loading = true;

    public RepliesPage(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        TalkSwitch.IsChecked = Config.TalkbackEnabled;
        OnlineSwitch.IsChecked = Config.OnlineVoices;
        LoadVoices();
        ShowRoute();
    }

    private AppConfig Config => _host.Config;

    public void OnHidden() => SavePrefix();

    private void LoadVoices()
    {
        _loading = true;
        var voices = Config.GetAllVoices();
        // A tuned voice replaces the original in the list, so there is one "Heart", not two.
        voices.RemoveAll(v => v.BuiltIn && Config.CustomVoices.Any(c => c.Id == TunedId(v.Id)));
        Voices.ItemsSource = voices;
        Voices.SelectedItem = voices.FirstOrDefault(v => v.Id == Config.ActiveVoiceId) ?? voices[0];
        ShowVoice((VoicePersona)Voices.SelectedItem);
        _loading = false;
    }

    private static string TunedId(string builtInId) => $"{builtInId}-tuned";

    private void ShowVoice(VoicePersona v)
    {
        bool was = _loading;
        _loading = true;
        SpeedSlider.Value = v.Speed;
        VolumeSlider.Value = v.Volume;
        PitchSlider.Value = v.PitchSemitones;
        WarmthSlider.Value = v.BassDb;
        PrefixBox.Text = v.PrefixPhrase;
        ResetButton.Visibility = v.BuiltIn ? Visibility.Collapsed : Visibility.Visible;
        ShowNumbers();
        _loading = was;
    }

    private void ShowNumbers()
    {
        SpeedRow.Hint = $"{SpeedSlider.Value:0.00}×";
        VolumeRow.Hint = $"{VolumeSlider.Value:0}%";
        PitchRow.Hint = $"{PitchSlider.Value:+0.0;-0.0;0}";
        WarmthRow.Hint = $"{WarmthSlider.Value:+0.0;-0.0;0} dB";
    }

    private void ShowRoute()
    {
        string other = Config.EffectiveAutoLanguages.FirstOrDefault(l => l != "en") ?? "";
        RouteCard.Visibility = other.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (other.Length == 0) return;
        string name = SpeechPage.Languages.FirstOrDefault(l => l.Code == other).Name ?? other;
        var route = _host.Talkback.RouteFor(other, Config, _host.Plan.UseNeuralVoice);
        AddVoiceButton.Visibility = route == TalkbackRoute.None ? Visibility.Visible : Visibility.Collapsed;
        RouteText.Text = string.Format(UiText.T(route switch
        {
            TalkbackRoute.Online => "{0} replies use Microsoft's online voice.",
            TalkbackRoute.WindowsVoice => "{0} replies use the voice installed in Windows, offline.",
            _ => "Windows has no voice for {0}, so those replies are only shown as text.",
        }), name);
    }

    private void Talk_Click(object sender, RoutedEventArgs e) { Config.TalkbackEnabled = TalkSwitch.IsChecked == true; _host.SaveConfig(); }

    private void Online_Click(object sender, RoutedEventArgs e)
    {
        Config.OnlineVoices = OnlineSwitch.IsChecked == true;
        _host.SaveConfig();
        ShowRoute();
    }

    private void AddVoice_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("ms-settings:speech") { UseShellExecute = true });
        TalkbackService.ForgetVoices();
    }

    private void Voices_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Voices.SelectedItem is not VoicePersona voice) return;
        Config.ActiveVoiceId = voice.Id;
        _host.SaveConfig();
        ShowVoice(voice);
    }

    private void Tune_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        ShowNumbers();
        Tune(v =>
        {
            v.Speed = SpeedSlider.Value;
            v.Volume = (int)VolumeSlider.Value;
            v.PitchSemitones = PitchSlider.Value;
            v.BassDb = WarmthSlider.Value;
        });
    }

    private void Prefix_LostFocus(object sender, RoutedEventArgs e) => SavePrefix();

    private void SavePrefix()
    {
        string prefix = PrefixBox.Text.Trim();
        if (prefix != Config.GetActiveVoice().PrefixPhrase) Tune(v => v.PrefixPhrase = prefix);
    }

    /// <summary>Changes the selected voice. Built-in voices get a tuned copy, so "Reset" can bring them back.</summary>
    private void Tune(Action<VoicePersona> change)
    {
        var voice = Config.GetActiveVoice();
        if (voice.BuiltIn)
        {
            voice.Id = TunedId(voice.Id);
            voice.BuiltIn = false;
            Config.CustomVoices.RemoveAll(v => v.Id == voice.Id);
            Config.CustomVoices.Add(voice);
            Config.ActiveVoiceId = voice.Id;
        }
        change(voice);
        _host.SaveConfig();
        ResetButton.Visibility = Visibility.Visible;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        string id = Config.ActiveVoiceId;
        Config.CustomVoices.RemoveAll(v => v.Id == id);
        Config.ActiveVoiceId = id.EndsWith("-tuned", StringComparison.Ordinal) ? id[..^"-tuned".Length] : "heart";
        _host.SaveConfig();
        LoadVoices();
    }

    private async void Listen_Click(object sender, RoutedEventArgs e)
    {
        SavePrefix();
        ListenButton.IsEnabled = false;
        try
        {
            var voice = Config.GetActiveVoice();
            await _host.Talkback.SpeakAsync($"{voice.PrefixPhrase} Hi, this is how I sound. Opening your calendar now.".Trim(), voice, "en", Config, _host.Plan.UseNeuralVoice);
        }
        finally { ListenButton.IsEnabled = true; }
    }
}
