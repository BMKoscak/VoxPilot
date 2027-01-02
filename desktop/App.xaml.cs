using System.IO;
using System.Windows;
using System.Windows.Threading;
using VoxPilot.Diagnostics;
using VoxPilot.Models;
using VoxPilot.Services;
using VoxPilot.Views;
using VoxPilot.Views.Pages;

namespace VoxPilot;

public partial class App : Application
{
    private const string InstanceName = "VoxPilot.Desktop.SingleInstance";

    private Mutex? _instance;
    private EventWaitHandle? _showRequest;
    private RegisteredWaitHandle? _showWait;
    private AssistantHost? _host;
    private PillWindow? _pill;
    private OverlayWindow? _overlay;
    private SettingsWindow? _settings;
    private TrayIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        string? Argument(string name)
        {
            int i = Array.IndexOf(e.Args, name);
            return i >= 0 ? (i + 1 < e.Args.Length ? e.Args[i + 1] : "") : null;
        }

        if (Argument("--selftest") is { } reportPath) { _ = SelfTest.RunAsync(reportPath); return; }
        if (Argument("--screenshots") is { } folder) { Screenshots.Run(folder); return; }

        _instance = new Mutex(true, InstanceName, out bool first);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        if (!first)
        {
            // Starting VoxPilot again opens the settings of the running one.
            _showRequest.Set();
            Shutdown();
            return;
        }

        AppPaths.ImportFromOlderVersion();
        var config = AppConfig.Load(AppPaths.Config);
        UiText.SetLanguage(config.EffectiveUiLanguage);
        ThemeService.Apply(config.ThemeMode);

        _host = new AssistantHost(config);
        HomePage.TrackActivity(_host, Dispatcher);
        _host.OverlayRequested += (request, badges) => Dispatcher.BeginInvoke(() => ShowOverlay(request, badges));
        _host.Watcher.ThemeChanged += () => Dispatcher.BeginInvoke(() => ThemeService.Apply(config.ThemeMode));

        _pill = new PillWindow(_host);
        _pill.SettingsRequested += () => OpenSettings(SettingsPage.Home);
        _pill.Show();
        _tray = new TrayIcon(_host, _pill, OpenSettings, Quit);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => Dispatcher.BeginInvoke(() => OpenSettings(SettingsPage.Home)), null, Timeout.Infinite, false);

        _host.Start();
        if (!config.SetupCompleted) new WelcomeWindow(_host).Show();
        else if (!e.Args.Contains("--background") && e.Args.Contains("--settings")) OpenSettings(SettingsPage.Home);
    }

    private void OpenSettings(SettingsPage page)
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow(_host!, _pill);
            _settings.Closed += (_, _) => _settings = null;
        }
        _settings.Show();
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        _settings.Open(page);
    }

    private void ShowOverlay(OverlayRequest request, List<UiNumberBadge> badges)
    {
        _overlay?.Close();
        _overlay = null;
        if (request == OverlayRequest.ShowNumbers && badges.Count > 0)
        {
            _overlay = new OverlayWindow(_host!.Os);
            _overlay.ShowNumbers(badges);
        }
        else if (request == OverlayRequest.ShowGrid)
        {
            _overlay = new OverlayWindow(_host!.Os);
            _overlay.ShowGrid();
        }
    }

    private void Quit()
    {
        _showWait?.Unregister(null);
        _tray?.Dispose();
        _overlay?.Close();
        _settings?.Close();
        _pill?.Close();
        _host?.Dispose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        _host?.Dispose();
    }

    /// <summary>A drawing or clipboard hiccup must not take the assistant down; it is written to a file instead.</summary>
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.Data, "crash.log"), $"{DateTime.Now:s} {e.Exception}{Environment.NewLine}{Environment.NewLine}"); }
        catch (IOException) { }
        e.Handled = _pill is { IsLoaded: true };
    }
}
