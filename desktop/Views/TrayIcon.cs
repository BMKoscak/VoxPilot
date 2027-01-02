using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using VoxPilot.Models;
using VoxPilot.Services;
using Forms = System.Windows.Forms;

namespace VoxPilot.Views;

/// <summary>Icon next to the clock, and the menu it shares with the pill.</summary>
public sealed class TrayIcon : IDisposable
{
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);

    private readonly AssistantHost _host;
    private readonly PillWindow _pill;
    private readonly Action<SettingsPage> _openSettings;
    private readonly Action _quit;
    private readonly Forms.NotifyIcon _icon;

    public TrayIcon(AssistantHost host, PillWindow pill, Action<SettingsPage> openSettings, Action quit)
    {
        (_host, _pill, _openSettings, _quit) = (host, pill, openSettings, quit);
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/voxpilot.ico"))!.Stream;
        _icon = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize), Text = "VoxPilot", Visible = true };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right) OpenMenu();
            else if (e.Button == Forms.MouseButtons.Left) { _pill.ShowPill(); _openSettings(SettingsPage.Home); }
        };
        _host.ViewChanged += _ => _pill.Dispatcher.BeginInvoke(ShowState);
        _host.AlertRaised += text => _pill.Dispatcher.BeginInvoke(() => _icon.ShowBalloonTip(8000, "VoxPilot", text, Forms.ToolTipIcon.None));
        _pill.MenuRequested += OpenMenu;
    }

    private void ShowState() => _icon.Text = "VoxPilot · " + UiText.T(_host.State switch
    {
        ListeningState.Listening => "Listening",
        ListeningState.Standby => "Sleeping",
        _ => "Microphone off",
    });

    public void OpenMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        void Add(string text, Action run, string keys = "", bool isChecked = false)
        {
            var item = new MenuItem { Header = UiText.T(text), InputGestureText = keys, IsChecked = isChecked };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        bool awake = _host.State == ListeningState.Listening;
        Add(awake ? "Stop listening" : "Listen now", () => { if (awake) _host.Sleep(); else _host.Wake(); }, _host.Config.ListenHotkey);
        Add("Dictation", _host.ToggleDictation, _host.Config.DictationHotkey, _host.Config.ContextMode == ContextMode.DictationOnly);
        Add("Mute the microphone", () => _host.SetMuted(!_host.Muted), isChecked: _host.Muted);
        menu.Items.Add(new Separator());
        foreach (var (mode, label) in new[] { (ListenMode.WakePhrase, "Wake phrase"), (ListenMode.PushToTalk, "Shortcut only"), (ListenMode.Always, "Always listening") })
            Add(label, () => _host.SetListenMode(mode), isChecked: _host.Config.ListenMode == mode);
        menu.Items.Add(new Separator());
        if (_pill.IsVisible) Add("Hide the pill", _pill.HidePill); else Add("Show the pill", _pill.ShowPill);
        Add("What you can say", () => _openSettings(SettingsPage.Commands));
        Add("Settings", () => _openSettings(SettingsPage.Home));
        menu.Items.Add(new Separator());
        Add("Quit VoxPilot", _quit);

        menu.Opened += (_, _) =>
        {
            // Without this the menu of a background app stays open when the user clicks elsewhere.
            if (PresentationSource.FromVisual(menu) is HwndSource source) SetForegroundWindow(source.Handle);
        };
        menu.IsOpen = true;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
