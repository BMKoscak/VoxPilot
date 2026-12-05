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
    private const uint ABE_TOP = 1;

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

        if (!_appBarRegistered)
        {
            SHAppBarMessage(ABM_NEW, ref abd);
            _appBarRegistered = true;
        }

        SHAppBarMessage(ABM_QUERYPOS, ref abd);
        abd.rc.Bottom = abd.rc.Top + desiredHeightPx;
        SHAppBarMessage(ABM_SETPOS, ref abd);
        return abd.rc;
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

    public DiscoveredApp? FindBestMatchingApp(string spokenQuery)
    {
        string q = NormalizeText(spokenQuery);
        if (string.IsNullOrWhiteSpace(q)) return null;

        // Built-in multilingual synonyms -> English canonical
        var multiSynonyms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bloc de notas"] = "notepad", ["beležnica"] = "notepad", ["beležnico"] = "notepad", ["beleznico"] = "notepad", ["блокнот"] = "notepad",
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
        var badges = new List<UiNumberBadge>();
        IntPtr fg = _lastExternalForegroundHwnd != IntPtr.Zero ? _lastExternalForegroundHwnd : GetForegroundWindow();
        if (fg == IntPtr.Zero) return badges;

        try
        {
            var root = AutomationElement.FromHandle(fg);
            if (root == null) return badges;

            var condition = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)
            );

            var all = root.FindAll(TreeScope.Descendants, condition);
            int num = 1;
            int maxItems = Math.Min(all.Count, 55);
            for (int i = 0; i < all.Count && badges.Count < maxItems; i++)
            {
                try
                {
                    var el = all[i];
                    if (el.Current.IsOffscreen || !el.Current.IsEnabled) continue;
                    Rect r = el.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 10 || r.Height < 10 || double.IsInfinity(r.Left)) continue;

                    badges.Add(new UiNumberBadge
                    {
                        Number = num++,
                        Name = el.Current.Name ?? "",
                        ScreenBounds = r,
                        ClickCenter = new System.Drawing.Point((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2)),
                        Element = el
                    });
                }
                catch { }
            }
        }
        catch { }

        ActiveNumberBadges = badges;
        return badges;
    }

    public bool ClickBadgeNumber(int number, out string summary)
    {
        var badge = ActiveNumberBadges.FirstOrDefault(b => b.Number == number);
        if (badge == null)
        {
            summary = $"Badge #{number} not on screen";
            return false;
        }

        SmoothMoveCursor(badge.ClickCenter.X, badge.ClickCenter.Y);
        Thread.Sleep(25);
        PerformMouseClick("left", false);
        string label = string.IsNullOrWhiteSpace(badge.Name) ? $"element #{number}" : $"\"{badge.Name}\" (#{number})";
        summary = $"Clicked {label}";
        return true;
    }

    public bool TryClickElementByName(string spokenTarget, out string summary)
    {
        summary = "";
        string needle = NormalizeText(spokenTarget);
        if (string.IsNullOrWhiteSpace(needle)) return false;

        var elements = ScanClickableElements();
        var match = elements.FirstOrDefault(e => NormalizeText(e.Name) == needle)
                 ?? elements.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Name) && NormalizeText(e.Name).Contains(needle));

        if (match == null) return false;

        SmoothMoveCursor(match.ClickCenter.X, match.ClickCenter.Y);
        Thread.Sleep(25);
        PerformMouseClick("left", false);
        summary = $"Clicked \"{match.Name}\"";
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

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (char ch in text)
        {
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
            case "refresh": TapVirtualKey(0x74); return "Refreshed";
            case "enter": TapVirtualKey(0x0D); return "Pressed Enter";
            case "escape": TapVirtualKey(0x1B); return "Pressed Escape";
            case "tab": TapVirtualKey(0x09); return "Pressed Tab";
            case "backspace": TapVirtualKey(0x08); return "Backspace";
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
