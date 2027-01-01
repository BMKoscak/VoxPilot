using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using VoxPilot.Models;

namespace VoxPilot.Services;

public class FocusContextInfo
{
    public IntPtr Hwnd { get; set; }
    public string WindowTitle { get; set; } = "Desktop";
    public string ProcessName { get; set; } = "explorer";
    public bool IsTextInputFocused { get; set; }
    public string FocusedControlLabel { get; set; } = "";
}

public class UiNumberBadge
{
    public int Number { get; set; }
    public string Name { get; set; } = "";
    public Rect ScreenBounds { get; set; }
    public System.Drawing.Point ClickCenter { get; set; }
    public AutomationElement? Element { get; set; }
}

public class NativeOsController
{
    #region Win32 P/Invoke

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder strText, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScanEx(char ch, IntPtr dwhkl);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

    [DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;

    private const uint ABM_NEW = 0x00000000;
    private const uint ABM_REMOVE = 0x00000001;
    private const uint ABM_QUERYPOS = 0x00000002;
    private const uint ABM_SETPOS = 0x00000003;
    private const uint ABM_GETTASKBARPOS = 0x00000005;
    private const uint ABE_LEFT = 0;
    private const uint ABE_TOP = 1;
    private const uint ABE_RIGHT = 2;
    private const uint ABE_BOTTOM = 3;

    private const uint GUI_CARETBLINKING = 0x00000001;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private const int SW_SHOWMINIMIZED = 2;
    private const int SW_SHOWMAXIMIZED = 3;
    private const int SW_RESTORE = 9;
    private const uint WM_CLOSE = 0x0010;

    #endregion

    private bool _appBarRegistered;
    private IntPtr _topBarHwnd;
    private IntPtr _lastExternalForegroundHwnd;
    public int LastDictatedCharCount { get; private set; }
    public List<DiscoveredApp> InstalledApps { get; private set; } = new();
    public List<UiNumberBadge> ActiveNumberBadges { get; private set; } = new();

    private static readonly HashSet<string> AlwaysEditableProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "notepad", "wordpad", "winword", "code", "devenv", "notepad++", "sublime_text",
        "obsidian", "wt", "cmd", "powershell", "pwsh"
    };

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc"
    };

    /// <summary>
    /// Makes the Top Voice Bar non-activating so clicking Top Bar buttons NEVER steals focus
    /// from the user's active document, browser input, or game.
    /// </summary>
    public void MakeWindowNonActivating(IntPtr hwnd)
    {
        _topBarHwnd = hwnd;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public void MakeOverlayClickThrough(IntPtr hwnd)
    {
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    /// <summary>
    /// Registers or unregisters a real Windows AppBar at the top edge of the primary screen
    /// so maximized windows snap cleanly underneath the bar just like Windows Voice Access.
    /// </summary>
    public RECT UpdateTopAppBar(IntPtr hwnd, int desiredHeightPx, bool reserveWorkArea)
    {
        var screenBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        if (!reserveWorkArea)
        {
            RemoveAppBar(hwnd);
            return new RECT
            {
                Left = screenBounds.Left,
                Top = screenBounds.Top,
                Right = screenBounds.Right,
                Bottom = screenBounds.Top + desiredHeightPx
            };
        }

        var abd = new APPBARDATA
        {
            cbSize = Marshal.SizeOf<APPBARDATA>(),
            hWnd = hwnd,
            uEdge = ABE_TOP,
            rc = new RECT
            {
                Left = screenBounds.Left,
                Top = screenBounds.Top,
                Right = screenBounds.Right,
                Bottom = screenBounds.Top + desiredHeightPx
            }
        };

        // Repositioning an already registered bar must start from a clean slate. QUERYPOS treats
        // our own previous reservation as occupied space, so a second dock call would stack another
        // bar-height onto the work area and push maximized windows far below the screen edge.
        if (_appBarRegistered)
            RemoveAppBar(hwnd);

        SHAppBarMessage(ABM_NEW, ref abd);
        _appBarRegistered = true;

        abd.rc.Left = screenBounds.Left;
        abd.rc.Top = screenBounds.Top;
        abd.rc.Right = screenBounds.Right;
        abd.rc.Bottom = screenBounds.Top + desiredHeightPx;
        SHAppBarMessage(ABM_QUERYPOS, ref abd);

        int top = screenBounds.Top;
        var taskbar = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (SHAppBarMessage(ABM_GETTASKBARPOS, ref taskbar) != 0 && taskbar.uEdge == ABE_TOP)
            top = Math.Max(top, taskbar.rc.Bottom);

        abd.rc.Left = screenBounds.Left;
        abd.rc.Right = screenBounds.Right;
        abd.rc.Top = top;
        abd.rc.Bottom = top + desiredHeightPx;
        SHAppBarMessage(ABM_SETPOS, ref abd);
        // SETPOS can write the approved rectangle back below the reserved strip. The bar itself
        // must stay on the edge we reserved, otherwise it drops by a full bar height.
        return new RECT
        {
            Left = screenBounds.Left,
            Top = top,
            Right = screenBounds.Right,
            Bottom = top + desiredHeightPx
        };
    }

    public void RemoveAppBar(IntPtr hwnd)
    {
        if (!_appBarRegistered || hwnd == IntPtr.Zero) return;
        var abd = new APPBARDATA
        {
            cbSize = Marshal.SizeOf<APPBARDATA>(),
            hWnd = hwnd
        };
        SHAppBarMessage(ABM_REMOVE, ref abd);
        _appBarRegistered = false;
    }

    /// <summary>
    /// Smart Context Inspector: Inspects the active foreground window and UIAutomation focused element
    /// to determine whether the user's cursor is inside an editable text field or controlling a general window.
    /// </summary>
    public FocusContextInfo InspectFocusContext()
    {
        IntPtr fg = GetForegroundWindow();
        int ownPid = Environment.ProcessId;
        if (fg != IntPtr.Zero)
        {
            GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid != ownPid)
            {
                _lastExternalForegroundHwnd = fg;
            }
            else if (_lastExternalForegroundHwnd != IntPtr.Zero)
            {
                fg = _lastExternalForegroundHwnd;
            }
        }

        var info = new FocusContextInfo { Hwnd = fg };
        if (fg == IntPtr.Zero) return info;

        info.WindowTitle = ReadWindowTitle(fg);
        info.ProcessName = ReadProcessName(fg);
        if (string.IsNullOrWhiteSpace(info.WindowTitle))
            info.WindowTitle = info.ProcessName;

        // 1. Check Win32 GUIThreadInfo caret & focused child class name
        uint tid = GetWindowThreadProcessId(fg, out _);
        var gui = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (GetGUIThreadInfo(tid, ref gui))
        {
            if ((gui.flags & GUI_CARETBLINKING) != 0 || gui.hwndCaret != IntPtr.Zero)
            {
                info.IsTextInputFocused = true;
                info.FocusedControlLabel = "Text Cursor";
                return info;
            }

            if (gui.hwndFocus != IntPtr.Zero)
            {
                var cls = ReadClassName(gui.hwndFocus);
                if (cls.Contains("Edit", StringComparison.OrdinalIgnoreCase) ||
                    cls.Contains("Scintilla", StringComparison.OrdinalIgnoreCase))
                {
                    info.IsTextInputFocused = true;
                    info.FocusedControlLabel = cls;
                    return info;
                }
            }
        }

        // 2. Known dedicated editor / terminal processes when focused
        if (AlwaysEditableProcesses.Contains(info.ProcessName))
        {
            info.IsTextInputFocused = true;
            info.FocusedControlLabel = info.ProcessName;
            return info;
        }

        // 3. Inspect UIAutomation.FocusedElement cleanly
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused != null)
            {
                var ct = focused.Current.ControlType;
                string elName = focused.Current.Name ?? "";
                info.FocusedControlLabel = elName;

                if (ct == ControlType.Edit)
                {
                    info.IsTextInputFocused = !focused.Current.IsOffscreen && focused.Current.IsEnabled;
                    return info;
                }

                if (ct == ControlType.ComboBox)
                {
                    if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out object vpObj) &&
                        vpObj is ValuePattern vp && !vp.Current.IsReadOnly)
                    {
                        info.IsTextInputFocused = true;
                        return info;
                    }
                }

                if (ct == ControlType.Document)
                {
                    // Distinguish editable documents / contenteditable boxes from read-only browser pages
                    bool isBrowser = BrowserProcesses.Contains(info.ProcessName);
                    if (!isBrowser)
                    {
                        info.IsTextInputFocused = true;
                        return info;
                    }

                    if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out object docVpObj) &&
                        docVpObj is ValuePattern docVp && !docVp.Current.IsReadOnly)
                    {
                        info.IsTextInputFocused = true;
                        return info;
                    }
                }
            }
        }
        catch { }

        return info;
    }

    public (ulong totalRamMb, ulong availRamMb, uint loadPct, long appRamMb) GetMemoryTelemetry()
    {
        var mem = new MEMORYSTATUSEX();
        GlobalMemoryStatusEx(mem);
        long appMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        return (mem.ullTotalPhys / (1024 * 1024), mem.ullAvailPhys / (1024 * 1024), mem.dwMemoryLoad, appMb);
    }

    #region Installed Apps Auto-Scanner + Custom Voice Nickname Resolver

    public async Task<List<DiscoveredApp>> ScanInstalledAppsAsync(AppConfig config)
    {
        var list = await Task.Run(() =>
        {
            var map = new Dictionary<string, DiscoveredApp>(StringComparer.OrdinalIgnoreCase);

            void AddEntry(string name, string target, string kind, string iconPath = "")
            {
                name = (name ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name)) return;
                string lower = name.ToLowerInvariant();
                if (lower.Contains("uninstall") || lower.Contains("readme") || lower.Contains("documentation"))
                    return;

                string key = $"{kind}:{name}";
                if (map.ContainsKey(name)) return;

                var entry = new DiscoveredApp
                {
                    Key = key,
                    Name = name,
                    LaunchTarget = target,
                    LaunchKind = kind,
                    IconSourcePath = iconPath
                };
                if (config.AppNicknames != null && config.AppNicknames.TryGetValue(key, out var savedNick))
                {
                    entry.CustomNicknames = savedNick;
                }
                else if (config.AppNicknames != null && config.AppNicknames.TryGetValue(name, out var byNameNick))
                {
                    entry.CustomNicknames = byNameNick;
                }
                map[name] = entry;
            }

            // 1. Core Windows tools & folders
            string winSys = Environment.SystemDirectory;
            AddEntry("Notepad", "notepad.exe", "BuiltIn", Path.Combine(winSys, "notepad.exe"));
            AddEntry("Calculator", "calc.exe", "BuiltIn", Path.Combine(winSys, "calc.exe"));
            AddEntry("File Explorer", "explorer.exe", "BuiltIn", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            AddEntry("Windows Settings", "ms-settings:", "BuiltIn");
            AddEntry("Task Manager", "taskmgr.exe", "BuiltIn", Path.Combine(winSys, "Taskmgr.exe"));
            AddEntry("Paint", "mspaint.exe", "BuiltIn", Path.Combine(winSys, "mspaint.exe"));
            AddEntry("Command Prompt", "cmd.exe", "BuiltIn", Path.Combine(winSys, "cmd.exe"));
            AddEntry("Windows Terminal", "wt.exe", "BuiltIn");
            AddEntry("Control Panel", "control.exe", "BuiltIn", Path.Combine(winSys, "control.exe"));
            AddEntry("Snipping Tool", "snippingtool.exe", "BuiltIn", Path.Combine(winSys, "SnippingTool.exe"));
            AddEntry("Downloads Folder", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "BuiltIn");
            AddEntry("Documents Folder", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BuiltIn");

            // 2. Start Menu .lnk shortcuts (Common & Current User)
            string[] startMenuRoots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            };

            foreach (var root in startMenuRoots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        string appName = Path.GetFileNameWithoutExtension(lnk);
                        AddEntry(appName, lnk, "Shortcut", lnk);
                    }
                }
                catch { }
            }

            // 3. Windows Store / UWP / Packaged Modern Apps via Get-StartApps
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -Command \"Get-StartApps | Select-Object Name, AppID | ConvertTo-Json -Compress\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    string json = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(4000);
                    if (!string.IsNullOrWhiteSpace(json) && json.TrimStart().StartsWith("["))
                    {
                        using var doc = JsonDocument.Parse(json);
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            string n = el.TryGetProperty("Name", out var np) ? (np.GetString() ?? "") : "";
                            string appId = el.TryGetProperty("AppID", out var ap) ? (ap.GetString() ?? "") : "";
                            if (!string.IsNullOrWhiteSpace(n) && !string.IsNullOrWhiteSpace(appId))
                            {
                                AddEntry(n, appId, "ShellApp");
                            }
                        }
                    }
                }
            }
            catch { }

            // 4. Registry Uninstall keys for standalone desktop apps not in Start Menu
            string[] regPaths =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var regPath in regPaths)
                {
                    try
                    {
                        using var baseKey = hive.OpenSubKey(regPath);
                        if (baseKey == null) continue;
                        foreach (var subName in baseKey.GetSubKeyNames())
                        {
                            using var sub = baseKey.OpenSubKey(subName);
                            if (sub == null) continue;
                            string dispName = sub.GetValue("DisplayName")?.ToString() ?? "";
                            string dispIcon = sub.GetValue("DisplayIcon")?.ToString() ?? "";
                            if (string.IsNullOrWhiteSpace(dispName) || string.IsNullOrWhiteSpace(dispIcon)) continue;

                            string exeCandidate = dispIcon.Split(',')[0].Trim('"').Trim();
                            if (exeCandidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exeCandidate))
                            {
                                AddEntry(dispName, exeCandidate, "Exe", exeCandidate);
                            }
                        }
                    }
                    catch { }
                }
            }

            return map.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        });

        // Extract icons on UI dispatcher thread
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            foreach (var app in list)
            {
                app.IconImage = TryExtractIcon(app.IconSourcePath);
            }
        });

        InstalledApps = list;
        return list;
    }

    private static ImageSource? TryExtractIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(28, 28));
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <param name="allowSoundAlike">Also accept names that only sound alike ("krom" → Chrome, "spotifaj" → Spotify).
    /// Only for explicit "open X" / "close X", never for bare phrases.</param>
    public DiscoveredApp? FindBestMatchingApp(string spokenQuery, bool allowSoundAlike = false)
    {
        var exact = FindBestMatchingAppCore(spokenQuery);
        if (exact != null || !allowSoundAlike) return exact;
        return FindSoundAlikeApp(spokenQuery);
    }

    private static readonly Dictionary<string, string> SpokenAppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google"] = "chrome", ["gugl"] = "chrome", ["google chrome"] = "chrome", ["krom"] = "chrome", ["kroma"] = "chrome", ["chroma"] = "chrome",
        ["worda"] = "word", ["vord"] = "word", ["excela"] = "excel", ["eksel"] = "excel", ["ekscel"] = "excel",
        ["powerpointa"] = "powerpoint", ["paverpoint"] = "powerpoint", ["spotifyja"] = "spotify", ["spotifaj"] = "spotify",
        ["discorda"] = "discord", ["diskord"] = "discord", ["teamse"] = "teams", ["tims"] = "teams", ["edga"] = "edge", ["edž"] = "edge",
        ["fajerfoks"] = "firefox", ["firefoxa"] = "firefox", ["kalkulatorja"] = "calculator", ["beležnice"] = "notepad",
        ["pribeležnice"] = "notepad", ["pribeleznice"] = "notepad", ["beleznice"] = "notepad",
        ["raziskovalca"] = "file explorer", ["nastavitev"] = "windows settings", ["outlooka"] = "outlook", ["autluk"] = "outlook"
    };

    private DiscoveredApp? FindSoundAlikeApp(string spokenQuery)
    {
        string q = NormalizeText(spokenQuery);
        if (q.Length < 3 || q.Split(' ').Length > 3) return null;
        if (SpokenAppAliases.TryGetValue(q, out var alias))
        {
            var viaAlias = FindBestMatchingAppCore(alias);
            if (viaAlias != null) return viaAlias;
        }

        string qKey = FuzzyPhrase.Key(q);
        // Slovenian case endings on app names ("Chroma", "Spotifyja", "Worda").
        string qKeyBase = System.Text.RegularExpressions.Regex.Replace(qKey, @"(?:ja|a|e|u|om)$", "");
        DiscoveredApp? best = null;
        double bestScore = 0;
        foreach (var app in InstalledApps)
        {
            var names = new List<string> { NormalizeText(app.Name) };
            names.AddRange(NormalizeText(app.Name).Split(' ').Where(w => w.Length >= 3));
            if (!string.IsNullOrWhiteSpace(app.CustomNicknames))
                names.AddRange(app.CustomNicknames.Split(',', ';', '|').Select(NormalizeText).Where(s => s.Length >= 3));

            foreach (var n in names)
            {
                string nk = FuzzyPhrase.Key(n);
                if (nk.Length < 3) continue;
                foreach (var k in new[] { qKey, qKeyBase })
                {
                    if (k.Length < 3 || Math.Abs(k.Length - nk.Length) > Math.Max(2, nk.Length / 3)) continue;
                    double sc = k == nk ? 1.0 : 1.0 - (double)FuzzyPhrase.Levenshtein(k, nk) / Math.Max(k.Length, nk.Length);
                    if (sc > bestScore) { bestScore = sc; best = app; }
                }
            }
        }
        return bestScore >= 0.74 ? best : null;
    }

    private DiscoveredApp? FindBestMatchingAppCore(string spokenQuery)
    {
        string q = NormalizeText(spokenQuery);
        if (string.IsNullOrWhiteSpace(q)) return null;

        // Built-in multilingual synonyms -> English canonical
        var multiSynonyms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bloc de notas"] = "notepad", ["beležnica"] = "notepad", ["beležnico"] = "notepad", ["beleznico"] = "notepad",
            ["beležnice"] = "notepad", ["beleznice"] = "notepad", ["блокнот"] = "notepad",
            ["calculadora"] = "calculator", ["rechner"] = "calculator", ["taschenrechner"] = "calculator", ["kalkulator"] = "calculator", ["калькулятор"] = "calculator",
            ["explorador"] = "file explorer", ["raziskovalec"] = "file explorer", ["проводник"] = "file explorer", ["files"] = "file explorer", ["explorer"] = "file explorer",
            ["nastavitve"] = "windows settings", ["einstellungen"] = "windows settings", ["configuración"] = "windows settings", ["settings"] = "windows settings",
            ["brskalnik"] = "edge", ["browser"] = "edge"
        };
        if (multiSynonyms.TryGetValue(q, out var mapped))
        {
            q = mapped;
        }

        // Pass 1: Exact match on any custom user Voice Nickname!
        foreach (var app in InstalledApps)
        {
            if (string.IsNullOrWhiteSpace(app.CustomNicknames)) continue;
            var aliases = app.CustomNicknames.Split(',', ';', '|')
                .Select(NormalizeText)
                .Where(s => s.Length > 0);
            foreach (var alias in aliases)
            {
                if (alias == q) return app;
            }
        }

        // Pass 2: Substring match on custom user Voice Nickname
        foreach (var app in InstalledApps)
        {
            if (string.IsNullOrWhiteSpace(app.CustomNicknames)) continue;
            var aliases = app.CustomNicknames.Split(',', ';', '|')
                .Select(NormalizeText)
                .Where(s => s.Length >= 2);
            foreach (var alias in aliases)
            {
                if (q.Contains(alias) || alias.Contains(q)) return app;
            }
        }

        // Pass 3: Exact normalized app name match
        foreach (var app in InstalledApps)
        {
            if (NormalizeText(app.Name) == q) return app;
        }

        // Pass 4: Scored token & prefix match
        DiscoveredApp? best = null;
        int bestScore = 0;
        var qTokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        foreach (var app in InstalledApps)
        {
            string normName = NormalizeText(app.Name);
            int score = 0;
            if (normName.StartsWith(q)) score += 90;
            else if (normName.Contains($" {q}") || normName.Contains(q)) score += 65;

            foreach (var qt in qTokens)
            {
                if (qt.Length < 2) continue;
                if (normName.Split(' ').Any(w => w == qt)) score += 45;
                else if (normName.Contains(qt)) score += 20;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = app;
            }
        }

        return bestScore >= 40 ? best : null;
    }

    public string LaunchDiscoveredApp(DiscoveredApp app)
    {
        if (app.LaunchKind == "ShellApp")
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.LaunchTarget}")
            {
                UseShellExecute = true
            });
            return $"Opened {app.Name}";
        }

        Process.Start(new ProcessStartInfo(app.LaunchTarget)
        {
            UseShellExecute = true
        });
        return $"Opened {app.Name}";
    }

    #endregion

    #region UIAutomation Number Overlay & Click-By-Name

    public List<UiNumberBadge> ScanClickableElements()
    {
        var badges = ScanVisibleElements(linksOnly: false, maxItems: 99);
        for (int i = 0; i < badges.Count; i++) badges[i].Number = i + 1;
        ActiveNumberBadges = badges;
        return badges;
    }

    /// <summary>
    /// Fast UIAutomation scan of the target window using a CacheRequest (one cross-process round trip
    /// instead of 5 per element — this was very slow in Chrome). Returns visible, enabled elements
    /// sorted top-to-bottom, left-to-right, so "link 1" is the first link you see on the page.
    /// </summary>
    public List<UiNumberBadge> ScanVisibleElements(bool linksOnly, int maxItems = 150)
    {
        var found = new List<UiNumberBadge>();
        IntPtr fg = _lastExternalForegroundHwnd != IntPtr.Zero ? _lastExternalForegroundHwnd : GetForegroundWindow();
        if (fg == IntPtr.Zero) return found;

        try
        {
            var root = AutomationElement.FromHandle(fg);
            if (root == null) return found;
            Rect winRect = root.Current.BoundingRectangle;

            System.Windows.Automation.Condition condition = linksOnly
                ? new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)
                : new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));

            var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.ControlTypeProperty);

            AutomationElementCollection all;
            using (cache.Activate())
            {
                all = root.FindAll(TreeScope.Descendants, condition);
            }

            var seenCenters = new HashSet<(int, int)>();
            foreach (AutomationElement el in all)
            {
                try
                {
                    var c = el.Cached;
                    if (c.IsOffscreen || !c.IsEnabled) continue;
                    Rect r = c.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 6 || r.Height < 6 || double.IsInfinity(r.Left)) continue;
                    if (!winRect.IsEmpty && !winRect.IntersectsWith(r)) continue;

                    var center = new System.Drawing.Point((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
                    if (!winRect.IsEmpty && !winRect.Contains(new System.Windows.Point(center.X, center.Y))) continue;
                    // Nested link/heading pairs report the same box — keep one.
                    if (!seenCenters.Add((center.X / 4, center.Y / 4))) continue;

                    found.Add(new UiNumberBadge
                    {
                        Name = (c.Name ?? "").Trim(),
                        ScreenBounds = r,
                        ClickCenter = center,
                        Element = el
                    });
                }
                catch { }
            }
        }
        catch { }

        return found
            .OrderBy(b => Math.Round(b.ScreenBounds.Top / 12.0))
            .ThenBy(b => b.ScreenBounds.Left)
            .Take(maxItems)
            .ToList();
    }

    /// <summary>
    /// Clicks the Nth visible link. With <paramref name="resultsOnly"/>, only "result-like" links count
    /// (long titles, e.g. Google search results) so "open the first result" skips the nav bar.
    /// </summary>
    public string ClickLinkByIndex(int index, bool resultsOnly)
    {
        var links = ScanVisibleElements(linksOnly: true, maxItems: 300);
        if (resultsOnly)
        {
            var results = links.Where(l => l.Name.Length >= 18 && l.ScreenBounds.Height >= 14).ToList();
            if (results.Count > 0) links = results;
        }
        else
        {
            links = links.Where(l => l.Name.Length >= 2).ToList();
        }

        if (links.Count == 0) return "No links found on screen";
        if (index < 1 || index > links.Count) return $"Only {links.Count} links on screen";

        var target = links[index - 1];
        ClickElement(target);
        return $"Opened link #{index}: \"{Shorten(target.Name, 50)}\"";
    }

    public bool TryClickLinkByText(string spokenText, out string summary)
    {
        summary = "";
        string needle = NormalizeText(spokenText);
        if (needle.Length < 2) return false;
        var links = ScanVisibleElements(linksOnly: true, maxItems: 300);
        var match = BestNameMatch(links, needle);
        if (match == null) return false;
        ClickElement(match);
        summary = $"Clicked link \"{Shorten(match.Name, 50)}\"";
        return true;
    }

    private static UiNumberBadge? BestNameMatch(List<UiNumberBadge> elements, string needle)
    {
        UiNumberBadge? best = null;
        double bestScore = 0;
        foreach (var e in elements)
        {
            string name = NormalizeText(e.Name);
            if (name.Length == 0) continue;
            double score;
            if (name == needle) score = 1.0;
            else if (name.StartsWith(needle + " ") || name.StartsWith(needle)) score = 0.9;
            else if (name.Contains(needle)) score = 0.8;
            else
            {
                // Tolerate small mishearings ("dawnload" vs "download"), word by word.
                var nWords = needle.Split(' ');
                int hits = nWords.Count(w => w.Length >= 3 && name.Split(' ').Any(x => Similarity(x, w) >= 0.8));
                score = nWords.Length == 0 ? 0 : 0.7 * hits / nWords.Length;
            }
            if (score > bestScore) { bestScore = score; best = e; }
        }
        return bestScore >= 0.55 ? best : null;
    }

    private void ClickElement(UiNumberBadge target)
    {
        EnsureExternalWindowFocused();
        SmoothMoveCursor(target.ClickCenter.X, target.ClickCenter.Y);
        Thread.Sleep(30);
        PerformMouseClick("left", false);
    }

    /// <summary>Normalized Levenshtein similarity in [0..1].</summary>
    public static double Similarity(string a, string b)
    {
        if (a == b) return 1.0;
        if (a.Length == 0 || b.Length == 0) return 0.0;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            }
        }
        return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public bool ClickBadgeNumber(int number, out string summary)
    {
        var badge = ActiveNumberBadges.FirstOrDefault(b => b.Number == number);
        if (badge == null)
        {
            summary = $"Badge #{number} not on screen";
            return false;
        }

        ClickElement(badge);
        string label = string.IsNullOrWhiteSpace(badge.Name) ? $"element #{number}" : $"\"{badge.Name}\" (#{number})";
        summary = $"Clicked {label}";
        return true;
    }

    public bool TryClickElementByName(string spokenTarget, out string summary)
    {
        summary = "";
        string needle = NormalizeText(spokenTarget);
        if (string.IsNullOrWhiteSpace(needle)) return false;

        var elements = ScanVisibleElements(linksOnly: false, maxItems: 400);
        var match = BestNameMatch(elements, needle);
        if (match == null) return false;

        ClickElement(match);
        summary = $"Clicked \"{Shorten(match.Name, 50)}\"";
        return true;
    }

    public void SmoothMoveCursor(int targetX, int targetY, int steps = 10)
    {
        GetCursorPos(out POINT start);
        for (int i = 1; i <= steps; i++)
        {
            double t = (double)i / steps;
            double ease = 1.0 - Math.Pow(1.0 - t, 3);
            int nx = (int)Math.Round(start.X + ((targetX - start.X) * ease));
            int ny = (int)Math.Round(start.Y + ((targetY - start.Y) * ease));
            SetCursorPos(nx, ny);
            Thread.Sleep(11);
        }
    }

    /// <summary>
    /// Inspects Windows Explorer COM windows to get the folder path of the active File Explorer window,
    /// falling back to Documents (or Desktop if requested).
    /// </summary>
    public string ResolveActiveTargetDirectory(bool preferDesktop = false)
    {
        if (preferDesktop)
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        try
        {
            IntPtr fg = _lastExternalForegroundHwnd != IntPtr.Zero ? _lastExternalForegroundHwnd : GetForegroundWindow();
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType != null)
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic windows = shell.Windows();
                int count = (int)windows.Count;
                string? anyExplorerPath = null;

                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        dynamic win = windows.Item(i);
                        if (win == null) continue;
                        string? path = win.Document?.Folder?.Self?.Path;
                        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
                        anyExplorerPath ??= path;
                        long winHwnd = (long)win.HWND;
                        if (fg != IntPtr.Zero && winHwnd == fg.ToInt64())
                        {
                            return path;
                        }
                    }
                    catch { }
                }

                if (!string.IsNullOrWhiteSpace(anyExplorerPath) &&
                    string.Equals(ReadProcessName(fg), "explorer", StringComparison.OrdinalIgnoreCase))
                {
                    return anyExplorerPath;
                }
            }
        }
        catch { }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    public string CreateNewFolder(string folderName, bool onDesktop = false, bool openAfter = true)
    {
        string baseDir = ResolveActiveTargetDirectory(onDesktop);
        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(folderName) ? $"New Folder {DateTime.Now:HHmm}" : folderName);
        string fullPath = Path.Combine(baseDir, safeName);
        Directory.CreateDirectory(fullPath);

        if (openAfter)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{fullPath}\"") { UseShellExecute = true });
        }
        return fullPath;
    }

    public string CreateNewFileOrDocument(string rawName, string initialContent = "", bool onDesktop = false)
    {
        string baseDir = ResolveActiveTargetDirectory(onDesktop);
        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(rawName) ? $"Document_{DateTime.Now:HHmm}.txt" : rawName);
        if (!Path.HasExtension(safeName))
        {
            safeName += ".txt";
        }

        string fullPath = Path.Combine(baseDir, safeName);
        if (!File.Exists(fullPath))
        {
            File.WriteAllText(fullPath, initialContent ?? "", Encoding.UTF8);
        }

        Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        return fullPath;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }
        return name.Trim().Trim('.');
    }

    #endregion

    #region Dictation, Shortcuts, Window & Mouse Actions

    public void EnsureExternalWindowFocused()
    {
        IntPtr cur = GetForegroundWindow();
        GetWindowThreadProcessId(cur, out uint pid);
        if (pid == Environment.ProcessId && _lastExternalForegroundHwnd != IntPtr.Zero)
        {
            SetForegroundWindow(_lastExternalForegroundHwnd);
            Thread.Sleep(25);
        }
    }

    public void TypeUnicodeString(string text, bool pressEnter = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        EnsureExternalWindowFocused();

        // Use the target window's keyboard layout so punctuation is sent as the real key the user's
        // layout uses (e.g. Shift+1 for '!' on US, Shift+1/Shift+' on Slovenian). Web editors such as
        // Google Docs ignore some VK_PACKET (Unicode) punctuation, which is why '!' and '?' went missing.
        IntPtr target = GetForegroundWindow();
        uint tid = GetWindowThreadProcessId(target, out _);
        IntPtr hkl = GetKeyboardLayout(tid);

        var inputs = new List<INPUT>(text.Length * 4);
        foreach (char ch in text)
        {
            if (ch == '\n')
            {
                AddVk(inputs, 0x0D, hkl, false);
                AddVk(inputs, 0x0D, hkl, true);
                continue;
            }

            if (IsPunctuationOrDigit(ch) && TryAddLayoutKey(inputs, ch, hkl)) continue;

            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE } }
            });
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } }
            });
        }

        var arr = inputs.ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        LastDictatedCharCount = text.Length;

        if (pressEnter)
        {
            Thread.Sleep(20);
            TapVirtualKey(0x0D);
        }
    }

    private static bool IsPunctuationOrDigit(char ch) =>
        ch < 128 && (char.IsDigit(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch));

    /// <summary>Adds a real key stroke for <paramref name="ch"/> if the layout has it with at most Shift.</summary>
    private static bool TryAddLayoutKey(List<INPUT> inputs, char ch, IntPtr hkl)
    {
        short scan = VkKeyScanEx(ch, hkl);
        if (scan == -1) return false;
        byte vk = (byte)(scan & 0xFF);
        int mods = (scan >> 8) & 0xFF;
        if (vk == 0 || (mods & ~1) != 0) return false; // needs Ctrl/Alt (AltGr) → use Unicode instead

        bool shift = (mods & 1) != 0;
        if (shift) AddVk(inputs, 0x10, hkl, false);
        AddVk(inputs, vk, hkl, false);
        AddVk(inputs, vk, hkl, true);
        if (shift) AddVk(inputs, 0x10, hkl, true);
        return true;
    }

    private static void AddVk(List<INPUT> inputs, ushort vk, IntPtr hkl, bool up)
    {
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKeyEx(vk, 0, hkl),
                    dwFlags = up ? KEYEVENTF_KEYUP : 0
                }
            }
        });
    }

    /// <summary>Closes the app the user is working in (Alt+F4), never the desktop or taskbar.</summary>
    public string CloseActiveApp()
    {
        IntPtr hWnd = _lastExternalForegroundHwnd != IntPtr.Zero ? _lastExternalForegroundHwnd : GetForegroundWindow();
        if (hWnd == IntPtr.Zero) return "No active app to close";

        string cls = ReadClassName(hWnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return "Nothing to close (desktop is active)";

        string title = ReadWindowTitle(hWnd);
        string proc = ReadProcessName(hWnd);
        if (IsIconic(hWnd)) ShowWindow(hWnd, SW_RESTORE);
        SetForegroundWindow(hWnd);
        Thread.Sleep(60);

        if (GetForegroundWindow() == hWnd)
        {
            KeyChord(0x12, 0x73); // Alt+F4 — lets the app ask "save changes?" like a normal close
        }
        else
        {
            PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        _lastExternalForegroundHwnd = IntPtr.Zero;
        return $"Closed {(string.IsNullOrWhiteSpace(title) ? proc : title)}";
    }

    /// <summary>Closes a named app's window ("close chrome", "zapri word").</summary>
    public string CloseAppByName(string query)
    {
        IntPtr hWnd = FindWindowByTitleOrProcess(query);
        if (hWnd == IntPtr.Zero)
        {
            var app = FindBestMatchingApp(query, allowSoundAlike: true);
            if (app != null) hWnd = FindWindowByTitleOrProcess(app.Name);
        }
        if (hWnd == IntPtr.Zero) return $"No open window matches \"{query}\"";

        string title = ReadWindowTitle(hWnd);
        PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        return $"Closed {title}";
    }

    public string CloseTabs(int count)
    {
        EnsureExternalWindowFocused();
        count = Math.Clamp(count, 1, 30);
        for (int i = 0; i < count; i++)
        {
            KeyChord(0x11, 0x57); // Ctrl+W
            Thread.Sleep(90);
        }
        return count == 1 ? "Closed tab" : $"Closed {count} tabs";
    }

    public string CloseAllTabs()
    {
        EnsureExternalWindowFocused();
        KeyChord3(0x11, 0x10, 0x57); // Ctrl+Shift+W closes the whole browser window (all its tabs)
        return "Closed all tabs in this window";
    }

    /// <summary>Moves the pointer to a named screen spot: center, top, bottom-left, ...</summary>
    public string MoveMouseToNamedPosition(string where)
    {
        var scr = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        double fx = 0.5, fy = 0.5;
        if (where.Contains("left")) fx = 0.12;
        if (where.Contains("right")) fx = 0.88;
        if (where.Contains("top")) fy = 0.12;
        if (where.Contains("bottom")) fy = 0.88;
        int x = scr.Left + (int)(scr.Width * fx);
        int y = scr.Top + (int)(scr.Height * fy);
        SmoothMoveCursor(x, y, steps: 14);
        return $"Moved cursor to {where}";
    }

    public string MoveMouseSmooth(int dx, int dy)
    {
        GetCursorPos(out POINT cur);
        var scr = System.Windows.Forms.SystemInformation.VirtualScreen;
        int nx = Math.Clamp(cur.X + dx, scr.Left, scr.Right - 1);
        int ny = Math.Clamp(cur.Y + dy, scr.Top, scr.Bottom - 1);
        SmoothMoveCursor(nx, ny, steps: 12);
        return $"Moved cursor ({nx}, {ny})";
    }

    /// <summary>
    /// "Take a photo": opens the Windows Camera app and presses its shutter (Space) once the camera
    /// is up. If Camera is already in front, just takes the shot.
    /// </summary>
    public string TakeCameraPhoto()
    {
        IntPtr fg = GetForegroundWindow();
        if (IsCameraWindow(fg))
        {
            TapVirtualKey(0x20);
            return "Took a photo (saved to Pictures\\Camera Roll)";
        }

        try
        {
            Process.Start(new ProcessStartInfo("microsoft.windows.camera:") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            return $"Could not open Camera: {ex.Message}";
        }

        Task.Run(() =>
        {
            // Wait for the Camera window, then give the sensor time to start before pressing the shutter.
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(150);
                IntPtr w = GetForegroundWindow();
                if (IsCameraWindow(w))
                {
                    Thread.Sleep(1800);
                    if (IsCameraWindow(GetForegroundWindow())) TapVirtualKey(0x20);
                    return;
                }
            }
        });
        return "Opening Camera and taking a photo (saved to Pictures\\Camera Roll)";
    }

    private static bool IsCameraWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        string proc = ReadProcessName(hWnd);
        string title = ReadWindowTitle(hWnd);
        if (proc.Equals("WindowsCamera", StringComparison.OrdinalIgnoreCase)) return true;
        // Packaged apps are hosted by ApplicationFrameHost; match the localized window title.
        return proc.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) &&
               (title.Equals("Camera", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("Kamera", StringComparison.OrdinalIgnoreCase) ||
                title.Equals("Fotoaparat", StringComparison.OrdinalIgnoreCase));
    }

    public bool ScratchLastDictation(out int erasedChars)
    {
        erasedChars = LastDictatedCharCount;
        if (erasedChars <= 0) return false;
        EnsureExternalWindowFocused();
        for (int i = 0; i < erasedChars; i++)
        {
            TapVirtualKey(0x08); // VK_BACK
        }
        LastDictatedCharCount = 0;
        return true;
    }

    public string ExecuteWindowCommand(string action, string target = "")
    {
        EnsureExternalWindowFocused();
        if (action == "show_desktop")
        {
            KeyChord(0x5B, 0x44);
            return "Toggled desktop";
        }
        if (action == "switch_window")
        {
            KeyChord(0x12, 0x09);
            return "Switched window";
        }

        IntPtr hWnd = string.IsNullOrWhiteSpace(target)
            ? (_lastExternalForegroundHwnd != IntPtr.Zero ? _lastExternalForegroundHwnd : GetForegroundWindow())
            : FindWindowByTitleOrProcess(target);

        if (hWnd == IntPtr.Zero) return "No matching window found";

        string title = ReadWindowTitle(hWnd);
        var work = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 48, 1920, 1032);

        switch (action)
        {
            case "focus":
                if (IsIconic(hWnd)) ShowWindow(hWnd, SW_RESTORE);
                SetForegroundWindow(hWnd);
                _lastExternalForegroundHwnd = hWnd;
                return $"Focused {title}";
            case "minimize":
                ShowWindow(hWnd, SW_SHOWMINIMIZED);
                return $"Minimized {title}";
            case "maximize":
                ShowWindow(hWnd, SW_SHOWMAXIMIZED);
                SetForegroundWindow(hWnd);
                return $"Maximized {title}";
            case "restore":
                ShowWindow(hWnd, SW_RESTORE);
                SetForegroundWindow(hWnd);
                return $"Restored {title}";
            case "close":
                PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return $"Closed {title}";
            case "snap_left":
                ShowWindow(hWnd, SW_RESTORE);
                MoveWindow(hWnd, work.Left, work.Top, work.Width / 2, work.Height, true);
                SetForegroundWindow(hWnd);
                return $"Snapped {title} left";
            case "snap_right":
                ShowWindow(hWnd, SW_RESTORE);
                MoveWindow(hWnd, work.Left + work.Width / 2, work.Top, work.Width / 2, work.Height, true);
                SetForegroundWindow(hWnd);
                return $"Snapped {title} right";
            default:
                return $"Window action: {action}";
        }
    }

    public string ExecuteShortcut(string name)
    {
        EnsureExternalWindowFocused();
        const byte CTRL = 0x11, SHIFT = 0x10, ALT = 0x12, WIN = 0x5B;
        switch (name)
        {
            case "copy": KeyChord(CTRL, 0x43); return "Copied";
            case "paste": KeyChord(CTRL, 0x56); return "Pasted";
            case "cut": KeyChord(CTRL, 0x58); return "Cut";
            case "undo": KeyChord(CTRL, 0x5A); return "Undid action";
            case "redo": KeyChord(CTRL, 0x59); return "Redid action";
            case "save": KeyChord(CTRL, 0x53); return "Saved";
            case "select_all": KeyChord(CTRL, 0x41); return "Selected all";
            case "find": KeyChord(CTRL, 0x46); return "Opened Find";
            case "new_tab": KeyChord(CTRL, 0x54); return "Opened new tab";
            case "close_tab": KeyChord(CTRL, 0x57); return "Closed tab";
            case "next_tab": KeyChord(CTRL, 0x09); return "Next tab";
            case "previous_tab": KeyChord3(CTRL, SHIFT, 0x09); return "Previous tab";
            case "reopen_tab": KeyChord3(CTRL, SHIFT, 0x54); return "Reopened closed tab";
            case "go_back": KeyChord(ALT, 0x25); return "Went back";
            case "go_forward": KeyChord(ALT, 0x27); return "Went forward";
            case "address_bar": KeyChord(CTRL, 0x4C); return "Focused address bar";
            case "zoom_in": KeyChord(CTRL, 0xBB); return "Zoomed in";
            case "zoom_out": KeyChord(CTRL, 0xBD); return "Zoomed out";
            case "page_down": TapVirtualKey(0x22); return "Page down";
            case "page_up": TapVirtualKey(0x21); return "Page up";
            case "go_top": KeyChord(CTRL, 0x24); return "Went to top";
            case "go_bottom": KeyChord(CTRL, 0x23); return "Went to bottom";
            case "new_window": KeyChord(CTRL, 0x4E); return "Opened new window";
            case "print": KeyChord(CTRL, 0x50); return "Opened print";
            case "bold": KeyChord(CTRL, 0x42); return "Bold";
            case "italic": KeyChord(CTRL, 0x49); return "Italic";
            case "underline": KeyChord(CTRL, 0x55); return "Underline";
            case "space": TapVirtualKey(0x20); return "Pressed Space";
            case "refresh": TapVirtualKey(0x74); return "Refreshed";
            case "enter": TapVirtualKey(0x0D); return "Pressed Enter";
            case "escape": TapVirtualKey(0x1B); return "Pressed Escape";
            case "tab": TapVirtualKey(0x09); return "Pressed Tab";
            case "backspace": TapVirtualKey(0x08); return "Backspace";
            case "delete_word": KeyChord(CTRL, 0x08); return "Deleted word";
            case "delete": TapVirtualKey(0x2E); return "Deleted";
            case "volume_up": TapVirtualKey(0xAF); TapVirtualKey(0xAF); TapVirtualKey(0xAF); return "Volume up";
            case "volume_down": TapVirtualKey(0xAE); TapVirtualKey(0xAE); TapVirtualKey(0xAE); return "Volume down";
            case "volume_mute": TapVirtualKey(0xAD); return "Toggled mute";
            case "media_play_pause": TapVirtualKey(0xB3); return "Media play/pause";
            case "media_next": TapVirtualKey(0xB0); return "Next track";
            case "media_prev": TapVirtualKey(0xB1); return "Previous track";
            case "start_menu": TapVirtualKey(WIN); return "Opened Start Menu";
            case "task_view": KeyChord(WIN, 0x09); return "Opened Task View";
            case "switch_window": KeyChord(ALT, 0x09); return "Switched window";
            case "lock_pc": LockWorkStation(); return "Locked PC";
            default: return $"Triggered {name}";
        }
    }

    public string ExecuteMouseZone(int zone, bool click)
    {
        var scr = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        zone = Math.Clamp(zone, 1, 9);
        int col = (zone - 1) % 3;
        int row = (zone - 1) / 3;
        int x = (int)((col + 0.5) * (scr.Width / 3.0));
        int y = (int)((row + 0.5) * (scr.Height / 3.0));
        SetCursorPos(x, y);
        if (click)
        {
            Thread.Sleep(25);
            PerformMouseClick("left", false);
            return $"Clicked grid zone {zone}";
        }
        return $"Moved cursor to zone {zone}";
    }

    public string MoveMouseRelative(int dx, int dy)
    {
        var scr = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        GetCursorPos(out POINT cur);
        int nx = Math.Clamp(cur.X + dx, 0, scr.Width - 1);
        int ny = Math.Clamp(cur.Y + dy, 0, scr.Height - 1);
        SetCursorPos(nx, ny);
        return $"Moved cursor ({nx}, {ny})";
    }

    public void PerformMouseClick(string button = "left", bool isDouble = false)
    {
        uint down = button == "right" ? MOUSEEVENTF_RIGHTDOWN : button == "middle" ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_LEFTDOWN;
        uint up = button == "right" ? MOUSEEVENTF_RIGHTUP : button == "middle" ? MOUSEEVENTF_MIDDLEUP : MOUSEEVENTF_LEFTUP;

        mouse_event(down, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(18);
        mouse_event(up, 0, 0, 0, UIntPtr.Zero);
        if (isDouble)
        {
            Thread.Sleep(55);
            mouse_event(down, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(18);
            mouse_event(up, 0, 0, 0, UIntPtr.Zero);
        }
    }

    public void ScrollMouse(int delta)
    {
        mouse_event(MOUSEEVENTF_WHEEL, 0, 0, delta, UIntPtr.Zero);
    }

    public string CaptureScreenshot()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "VoxPilot");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        using var bmp = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(System.Drawing.Point.Empty, System.Drawing.Point.Empty, bounds.Size);
        }
        bmp.Save(path, ImageFormat.Png);
        return $"Saved screenshot ({Path.GetFileName(path)})";
    }

    #endregion

    #region Helpers

    public static string NormalizeText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)) sb.Append(c);
            else sb.Append(' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string ReadWindowTitle(IntPtr hWnd)
    {
        int len = GetWindowTextLength(hWnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ReadClassName(IntPtr hWnd)
    {
        var sb = new StringBuilder(128);
        GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ReadProcessName(IntPtr hWnd)
    {
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return "";
            return Process.GetProcessById((int)pid).ProcessName;
        }
        catch { return ""; }
    }

    private IntPtr FindWindowByTitleOrProcess(string query)
    {
        string needle = query.ToLowerInvariant().Trim();
        IntPtr found = IntPtr.Zero;
        int ownPid = Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == ownPid) return true;

            string title = ReadWindowTitle(hWnd);
            string proc = ReadProcessName(hWnd);
            if ((!string.IsNullOrEmpty(title) && title.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(proc) && proc.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            {
                found = hWnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static void TapVirtualKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static void KeyChord3(byte mod1, byte mod2, byte key)
    {
        keybd_event(mod1, 0, 0, UIntPtr.Zero);
        keybd_event(mod2, 0, 0, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(mod2, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(mod1, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static void KeyChord(byte mod, byte key)
    {
        keybd_event(mod, 0, 0, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        Thread.Sleep(12);
        keybd_event(mod, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    #endregion
}
