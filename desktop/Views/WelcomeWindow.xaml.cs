using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;
using VoxPilot.Views.Pages;

namespace VoxPilot.Views;

/// <summary>First start: languages, a microphone that really works, and one successful command.</summary>
public partial class WelcomeWindow : Window
{
    private readonly AssistantHost _host;
    private int _step = 1;
    private bool _loading;
    private bool _heardSound;

    public WelcomeWindow(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        Height = Math.Min(Height, work.Height - 24);
        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);

        var mine = host.Config.EffectiveAutoLanguages;
        foreach (var (code, name) in SpeechPage.Languages.OrderByDescending(l => mine.Contains(l.Code)).Take(12))
        {
            var check = new CheckBox { Content = name, Tag = code, IsChecked = mine.Contains(code), Margin = new Thickness(0, 4, 20, 4), FontSize = 14 };
            check.SetResourceReference(ForegroundProperty, "Text");
            LanguageChecks.Children.Add(check);
        }
        KeyChoice.IsChecked = host.Config.ListenMode == ListenMode.PushToTalk;

        _host.LevelChanged += OnLevel;
        _host.ViewChanged += OnView;
        Closed += (_, _) =>
        {
            _host.LevelChanged -= OnLevel;
            _host.ViewChanged -= OnView;
            _host.Config.SetupCompleted = true;
            _host.SaveConfig();
            _host.SetListenMode(_host.Config.ListenMode);
        };
        ShowStep();
    }

    internal void ShowStep(int step) { _step = step; ShowStep(); }

    private void ShowStep()
    {
        Step1.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        StepText.Text = string.Format(UiText.T("Step {0} of 3"), _step);
        NextButton.Content = UiText.T(_step == 3 ? "Finish" : "Next");
        if (_step == 2) PrepareMicrophoneStep();
        if (_step == 3) PrepareTryStep();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 1) SaveFirstStep();
        if (_step == 3) { Close(); return; }
        _step++;
        ShowStep();
    }

    private void Back_Click(object sender, RoutedEventArgs e) { _step--; ShowStep(); }

    private void SaveFirstStep()
    {
        var languages = LanguageChecks.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        if (languages.Count > 0) _host.Config.AutoLanguages = languages;
        _host.Config.ModelId = PowerPlan.RecommendedModel(_host.Machine, languages is ["en"]);
        // Wake words in languages the user does not speak only cause false alarms.
        if (!languages.Contains("sl")) _host.Config.WakePhrases.Remove("zbudi se");
        _host.SetListenMode(KeyChoice.IsChecked == true ? ListenMode.PushToTalk : ListenMode.WakePhrase);
        _ = _host.PreloadModelAsync();
    }

    private void PrepareMicrophoneStep()
    {
        _heardSound = false;
        // Listen even when "shortcut only" was chosen, otherwise there is nothing to test.
        if (!_host.Microphone.IsRunning) _host.Microphone.Start();
        _loading = true;
        MicBox.Items.Clear();
        MicBox.Items.Add(new ComboBoxItem { Content = UiText.T("Automatic"), Tag = "" });
        var devices = MicrophoneService.ListDevices();
        foreach (var d in devices) MicBox.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Name });
        MicBox.SelectedIndex = devices.FindIndex(d => MicrophonePicker.SameName(d.Name, _host.Config.MicrophoneName)) + 1;
        _loading = false;
        MicText.Text = UiText.T(devices.Count == 0 ? "No microphone found. Connect one and it starts by itself." : "The bar should move while you talk.");
        MicResult.Text = UiText.T("Waiting for your voice…");
        PrivacyButton.Visibility = Visibility.Visible;
    }

    private void PrepareTryStep()
    {
        bool key = _host.Config.ListenMode == ListenMode.PushToTalk;
        string wake = AssistantHost.WakePhrases(_host.Config).FirstOrDefault(p => p.Lang == UiText.Language).Text ?? AssistantHost.WakePhrases(_host.Config)[0].Text;
        TryTitle.Text = key ? string.Format(UiText.T("Press {0}"), _host.Config.ListenHotkey) : string.Format(UiText.T("Say “{0}”"), char.ToUpper(wake[0]) + wake[1..]);
        Ideas.ItemsSource = UiText.Language == "sl"
            ? new[] { "“Odpri kalkulator”", "“Koliko je ura?”", "“Pokaži številke”" }
            : new[] { "“Open calculator”", "“What time is it?”", "“Show numbers”" };
        _host.SetListenMode(_host.Config.ListenMode);
        OnView(_host.View);
    }

    private void OnLevel(double level, double gate) => Dispatcher.BeginInvoke(() =>
    {
        if (_step != 2) return;
        Meter.Value = Math.Sqrt(level) * 100;
        if (_heardSound || level <= gate) return;
        _heardSound = true;
        MicResult.Text = string.Format(UiText.T("Good, I can hear you through {0}."), _host.Microphone.ActiveDevice.Length > 0 ? _host.Microphone.ActiveDevice : UiText.T("the microphone"));
        PrivacyButton.Visibility = Visibility.Collapsed;
    });

    private void OnView(AssistantView view) => Dispatcher.BeginInvoke(() =>
    {
        if (_step != 3) return;
        Download.Visibility = view is { Phase: AssistantPhase.Preparing, Percent: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        Download.Value = view.Percent;
        TryState.Text = view.Phase switch
        {
            AssistantPhase.Preparing => UiText.T("Getting ready"),
            AssistantPhase.Listening or AssistantPhase.Hearing => UiText.T("Listening"),
            AssistantPhase.Working => UiText.T("One moment"),
            AssistantPhase.Done => UiText.T("It works"),
            AssistantPhase.NotUnderstood => UiText.T("I heard you, but I don't know that command"),
            AssistantPhase.Problem => UiText.T("Needs your attention"),
            _ => UiText.T("Waiting for you"),
        };
        TryHeard.Text = view.Heard.Length > 0 ? $"“{view.Heard}” · {UiText.Status(view.Message)}" : UiText.Status(view.Message);
    });

    private void Mic_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedItem is not ComboBoxItem { Tag: string name }) return;
        _host.Config.MicrophoneName = name;
        _host.SaveConfig();
        _heardSound = false;
        MicResult.Text = UiText.T("Waiting for your voice…");
    }

    private void Privacy_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true });
}
