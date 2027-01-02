using Microsoft.Win32;
using VoxPilot.Core;

namespace VoxPilot.Services;

/// <summary>
/// The things that happen to laptops: the lid closes, the charger goes in, a dock or headset is connected, the
/// scaling changes. Raises one settled event for each instead of the burst Windows sends.
/// </summary>
public sealed class SystemWatcher : IDisposable
{
    public const int WM_DEVICECHANGE = 0x0219;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_SETTINGCHANGE = 0x001A;
    private const int DBT_DEVNODES_CHANGED = 0x0007;

    private readonly Func<BatteryInfo> _battery;
    private readonly System.Threading.Timer _devices, _display, _power, _resume;

    public event Action? Suspending;
    public event Action? Resumed;
    public event Action<bool>? LockChanged;
    public event Action? PowerChanged;
    public event Action? DisplayChanged;
    public event Action? DevicesChanged;
    public event Action? ThemeChanged;

    public SystemWatcher(Func<BatteryInfo> battery)
    {
        _battery = battery;
        _devices = Settled(() => DevicesChanged?.Invoke());
        _display = Settled(() => DisplayChanged?.Invoke());
        _power = Settled(() => PowerChanged?.Invoke());
        _resume = Settled(() => Resumed?.Invoke());
        SystemEvents.PowerModeChanged += OnPowerMode;
        SystemEvents.SessionSwitch += OnSession;
        SystemEvents.DisplaySettingsChanged += OnDisplay;
        SystemEvents.UserPreferenceChanged += OnPreference;
    }

    private static System.Threading.Timer Settled(Action action) => new(_ => action(), null, Timeout.Infinite, Timeout.Infinite);

    public MachineState ReadMachine(int totalRamMb)
    {
        var b = _battery();
        return new MachineState(totalRamMb, Environment.ProcessorCount, b.Present, b.Present && !b.PluggedIn, IsBatterySaverOn(), b.Percent);
    }

    /// <summary>Windows Battery saver / Energy saver, including "always on" chosen while plugged in.</summary>
    private static bool IsBatterySaverOn()
    {
        try { return GetSystemPowerStatus(out var s) && s.SystemStatusFlag == 1; }
        catch (EntryPointNotFoundException) { return false; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    /// <summary>Window messages from the pill, which always exists while VoxPilot runs.</summary>
    public void OnWindowMessage(int message, IntPtr wParam)
    {
        if (message == WM_DEVICECHANGE && wParam.ToInt64() == DBT_DEVNODES_CHANGED) _devices.Change(900, Timeout.Infinite);
        else if (message == WM_DISPLAYCHANGE) _display.Change(400, Timeout.Infinite);
    }

    private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend: Suspending?.Invoke(); break;
            // Audio drivers and displays need a moment after the lid opens.
            case PowerModes.Resume: _resume.Change(1500, Timeout.Infinite); break;
            case PowerModes.StatusChange: _power.Change(700, Timeout.Infinite); break;
        }
    }

    private void OnSession(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect) LockChanged?.Invoke(true);
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect) LockChanged?.Invoke(false);
    }

    private void OnDisplay(object? sender, EventArgs e) => _display.Change(400, Timeout.Infinite);

    private void OnPreference(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
            ThemeChanged?.Invoke();
        if (e.Category == UserPreferenceCategory.Desktop) _display.Change(400, Timeout.Infinite);
    }

    public void Dispose()
    {
        // SystemEvents is static: without this the whole app stays alive through these handlers.
        SystemEvents.PowerModeChanged -= OnPowerMode;
        SystemEvents.SessionSwitch -= OnSession;
        SystemEvents.DisplaySettingsChanged -= OnDisplay;
        SystemEvents.UserPreferenceChanged -= OnPreference;
        foreach (var t in new[] { _devices, _display, _power, _resume }) t.Dispose();
    }
}
