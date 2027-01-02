using System.Windows;
using System.Windows.Controls;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class AppsPage : UserControl, ISettingsPage
{
    private readonly AssistantHost _host;

    public AppsPage(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        Fill();
    }

    public void OnShown() => _host.AppsChanged += OnApps;
    public void OnHidden() => _host.AppsChanged -= OnApps;
    private void OnApps() => Dispatcher.BeginInvoke(Fill);
    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Fill();

    private void Fill()
    {
        string q = Search.Text.Trim();
        var all = _host.Os.InstalledApps;
        var shown = q.Length == 0
            // Apps with a nickname first: those are the ones people come back to edit.
            ? all.OrderByDescending(a => !string.IsNullOrWhiteSpace(a.CustomNicknames)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
            : all.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || a.CustomNicknames.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Apps.ItemsSource = shown;
        Count.Text = string.Format(UiText.T("{0} apps"), shown.Count);
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        RescanButton.IsEnabled = false;
        try { await _host.Os.ScanInstalledAppsAsync(_host.Config); Fill(); }
        finally { RescanButton.IsEnabled = true; }
    }

    private void Nickname_LostFocus(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DiscoveredApp app) return;
        string names = app.CustomNicknames.Trim();
        _host.Config.AppNicknames.TryGetValue(app.Key, out string? saved);
        if (names == (saved ?? "")) return;
        if (names.Length == 0) _host.Config.AppNicknames.Remove(app.Key);
        else _host.Config.AppNicknames[app.Key] = names;
        _host.SaveConfig();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DiscoveredApp app) return;
        try { _host.Os.LaunchDiscoveredApp(app); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.FileNotFoundException) { Count.Text = ex.Message; }
    }
}
