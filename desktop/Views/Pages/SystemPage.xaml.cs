using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class SystemPage : UserControl
{
    private static readonly (string Id, string Label)[] Themes = [("System", "Same as Windows"), ("Light", "Light"), ("Dark", "Dark")];
    private static readonly (PillEdge Edge, double Along, string Label)[] Places =
    [
        (PillEdge.Top, 0.5, "Top centre"), (PillEdge.Top, 0, "Top left"), (PillEdge.Top, 1, "Top right"),
        (PillEdge.Bottom, 0.5, "Bottom centre"), (PillEdge.Bottom, 0, "Bottom left"), (PillEdge.Bottom, 1, "Bottom right"),
    ];

    private readonly AssistantHost _host;
    private readonly PillWindow? _pill;
    private readonly bool _loading = true;

    public SystemPage(AssistantHost host, PillWindow? pill)
    {
        _host = host;
        _pill = pill;
        InitializeComponent();

        Fill(ThemeBox, Themes.Select(t => (UiText.T(t.Label), (object)t.Id)), Config.ThemeMode);
        Fill(UiLanguageBox, [(UiText.T("Same as Windows"), "auto"), ("English", "en"), ("Slovenščina", "sl")], Config.UiLanguage);
        Fill(PlaceBox, Places.Select((p, i) => (UiText.T(p.Label), (object)i)), Array.FindIndex(Places, p => p.Edge == Config.PillEdge && Math.Abs(p.Along - Config.PillAlong) < 0.01));
        Fill(ListenKeyBox, HotkeySpec.Presets.Union([Config.ListenHotkey]).Select(k => (k, (object)k)), Config.ListenHotkey);
        DictateKey.Text = Config.DictationHotkey;
        NumbersKey.Text = Config.NumbersHotkey;
        FullScreenSwitch.IsChecked = Config.HideInFullScreen;
        PowerSwitch.IsChecked = Config.AdaptToPower;
        StartupSwitch.IsChecked = StartupRegistration.IsEnabled;
        LogSwitch.IsChecked = Config.KeepRecognitionLog;
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
        AboutRow.Hint = string.Format(UiText.T("Version {0}. Free and open source, MIT licence."), version);
        ShowTakenHotkeys();
        _loading = false;
    }

    private AppConfig Config => _host.Config;

    private static void Fill(ComboBox box, IEnumerable<(string Label, object Value)> items, object selected)
    {
        foreach (var (label, value) in items)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            box.Items.Add(item);
            if (Equals(value, selected)) box.SelectedItem = item;
        }
    }

    private static T? Chosen<T>(ComboBox box) => box.SelectedItem is ComboBoxItem { Tag: T value } ? value : default;

    private void ShowTakenHotkeys()
    {
        bool taken = _pill is { TakenHotkeys.Count: > 0 };
        TakenCard.Visibility = taken ? Visibility.Visible : Visibility.Collapsed;
        if (taken) TakenText.Text = string.Format(UiText.T("Another app already uses {0}. Choose a different shortcut."), string.Join(", ", _pill!.TakenHotkeys));
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        Config.ThemeMode = Chosen<string>(ThemeBox) ?? "System";
        _host.SaveConfig();
        ThemeService.Apply(Config.ThemeMode);
    }

    private void UiLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        Config.UiLanguage = Chosen<string>(UiLanguageBox) ?? "auto";
        _host.SaveConfig();
        UiText.SetLanguage(Config.EffectiveUiLanguage);
    }

    private void Place_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PlaceBox.SelectedItem is not ComboBoxItem { Tag: int i }) return;
        (Config.PillEdge, Config.PillAlong) = (Places[i].Edge, Places[i].Along);
        _host.SaveConfig();
    }

    private async void ListenKey_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        Config.ListenHotkey = Chosen<string>(ListenKeyBox) ?? Config.ListenHotkey;
        _host.SaveConfig();
        await Task.Delay(200); // the pill registers the new shortcut first
        ShowTakenHotkeys();
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        Config.HideInFullScreen = FullScreenSwitch.IsChecked == true;
        Config.AdaptToPower = PowerSwitch.IsChecked == true;
        _host.SaveConfig();
    }

    private void Startup_Click(object sender, RoutedEventArgs e) => StartupRegistration.IsEnabled = StartupSwitch.IsChecked == true;

    private void Log_Click(object sender, RoutedEventArgs e)
    {
        Config.KeepRecognitionLog = LogSwitch.IsChecked == true;
        _host.SaveConfig();
        if (!Config.KeepRecognitionLog) RecognitionLog.Delete();
    }

    private void Folder_Click(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(AppPaths.Data) { UseShellExecute = true });
    private void GitHub_Click(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("https://github.com/BMKoscak/VoxPilot") { UseShellExecute = true });
}
