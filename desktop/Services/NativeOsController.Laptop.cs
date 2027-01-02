using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VoxPilot.Core;
using VoxPilot.Models;

namespace VoxPilot.Services;

/// <summary>Multi-monitor, battery, undo and permission helpers.</summary>
public partial class NativeOsController
{
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT value, int size);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT minPosition, maxPosition;
        public RECT normalPosition;
    }

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int ERROR_ACCESS_DENIED = 5;

    private UndoStep? _undo;
    private static readonly Lazy<bool> SelfElevated = new(() => Environment.IsPrivilegedProcess);

    internal void UseApps(List<DiscoveredApp> apps) => InstalledApps = apps;

    /// <summary>The way back from the action that just ran, if there is one. Can be taken once.</summary>
    public UndoStep? TakeUndo() => Interlocked.Exchange(ref _undo, null);

    /// <summary>The screen with the window the user is working in, not simply the laptop's own display.</summary>
    public System.Windows.Forms.Screen ActiveScreen()
    {
        IntPtr hwnd = _lastExternalForegroundHwnd != IntPtr.Zero ? _lastExternalForegroundHwnd : GetForegroundWindow();
        return hwnd != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(hwnd)
            : System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
    }

    /// <summary>A game, video or presentation fills the screen, so the pill should stay out of the way.</summary>
    public static bool IsFullScreenAppActive()
    {
        try { return SHQueryUserNotificationState(out int s) == 0 && s is 2 or 3 or 4; }
        catch { return false; }
    }

    public BatteryInfo ReadBattery()
    {
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        bool none = ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
                    || ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown;
        return new BatteryInfo(
            !none,
            (int)Math.Round(Math.Clamp(ps.BatteryLifePercent, 0, 1) * 100),
            ps.PowerLineStatus != System.Windows.Forms.PowerLineStatus.Offline,
            ps.BatteryLifeRemaining);
    }

    public void OpenTarget(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    public void RunShellCommand(string command) =>
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c {command}") { CreateNoWindow = true, UseShellExecute = false });

    /// <summary>Types once the app that was just launched has opened its window and has focus.</summary>
    public void TypeIntoNextWindow(string text)
    {
        IntPtr before = GetForegroundWindow();
        Task.Run(async () =>
        {
            if (!await WaitForNewWindowAsync(before, TimeSpan.FromSeconds(10))) return;
            try { TypeUnicodeString(text); } catch (InputBlockedException) { }
        });
    }

    /// <summary>Waits until another window comes to the front and settles. False when nothing opened in time.</summary>
    public async Task<bool> WaitForNewWindowAsync(IntPtr before, TimeSpan timeout)
    {
        long until = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        IntPtr candidate = IntPtr.Zero;
        int stable = 0;
        while (Environment.TickCount64 < until)
        {
            await Task.Delay(100);
            IntPtr now = GetForegroundWindow();
            if (now == IntPtr.Zero || now == before) { stable = 0; continue; }
            GetWindowThreadProcessId(now, out uint pid);
            if (pid == Environment.ProcessId) { stable = 0; continue; }
            stable = now == candidate ? stable + 1 : 0;
            candidate = now;
            if (stable < 4) continue;
            _lastExternalForegroundHwnd = now;
            return true;
        }
        return false;
    }

    /// <summary>Moves a window so its visible edge, not its invisible resize border, lands on the rectangle.</summary>
    private static void MoveVisibleFrame(IntPtr hWnd, int x, int y, int w, int h)
    {
        int l = 0, t = 0, r = 0, b = 0;
        if (GetWindowRect(hWnd, out RECT outer) &&
            DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0)
        {
            l = frame.Left - outer.Left; t = frame.Top - outer.Top;
            r = outer.Right - frame.Right; b = outer.Bottom - frame.Bottom;
        }
        MoveWindow(hWnd, x - l, y - t, w + l + r, h + t + b, true);
    }

    private void RememberPlacement(IntPtr hWnd)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (GetWindowPlacement(hWnd, ref p))
            _undo = new UndoStep(UndoKind.Window, () => SetWindowPlacement(hWnd, ref p));
    }

    private static bool TryDeleteEmptyFolder(string path)
    {
        try { Directory.Delete(path, recursive: false); return true; }
        catch { return false; }
    }

    private static bool TryDeleteUntouchedFile(string path, long expectedSize)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length != expectedSize) return false;
            File.Delete(path);
            return true;
        }
        catch { return false; }
    }

    private bool IsForegroundBlocked()
    {
        if (SelfElevated.Value) return false;
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        IntPtr process = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out IntPtr token))
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED;
            try { return GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out _) && elevated != 0; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }
}
