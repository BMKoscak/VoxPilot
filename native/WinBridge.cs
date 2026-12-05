using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VoxPilotBridge
{
    public class Program
    {
        // Win32 P/Invoke declarations
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder strText, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern bool LockWorkStation();

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX()
            {
                this.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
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
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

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

        private const int SW_HIDE = 0;
        private const int SW_SHOWNORMAL = 1;
        private const int SW_SHOWMINIMIZED = 2;
        private const int SW_SHOWMAXIMIZED = 3;
        private const int SW_RESTORE = 9;
        private const uint WM_CLOSE = 0x0010;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;

        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_NOREPEAT = 0x4000;

        private static readonly object OutLock = new object();
        private static JavaScriptSerializer Json = new JavaScriptSerializer();
        private static SpeechSynthesizer DirectSynth = null;
        private static List<Dictionary<string, object>> CachedStartMenuApps = null;

        private class HotkeyWindow : NativeWindow, IDisposable
        {
            private const int WM_HOTKEY = 0x0312;

            public HotkeyWindow()
            {
                CreateParams cp = new CreateParams();
                cp.Caption = "VoxPilotHotkeySink";
                this.CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_HOTKEY)
                {
                    int id = m.WParam.ToInt32();
                    string action = "toggle_listen";
                    if (id == 1) action = "toggle_listen";
                    else if (id == 2) action = "push_dictate";
                    else if (id == 3) action = "stop_talkback";

                    Dictionary<string, object> evt = new Dictionary<string, object>();
                    evt["event"] = "hotkey";
                    evt["action"] = action;
                    WriteJson(evt);
                }
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                this.DestroyHandle();
            }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = Encoding.UTF8;
            Json.MaxJsonLength = 32 * 1024 * 1024;

            try
            {
                DirectSynth = new SpeechSynthesizer();
                DirectSynth.SetOutputToDefaultAudioDevice();
            }
            catch (Exception)
            {
                DirectSynth = null;
            }

            // Start global hotkey message pump in background STA thread
            Thread hotkeyThread = new Thread(RunHotkeyLoop);
            hotkeyThread.IsBackground = true;
            hotkeyThread.SetApartmentState(ApartmentState.STA);
            hotkeyThread.Start();

            Dictionary<string, object> ready = new Dictionary<string, object>();
            ready["event"] = "ready";
            ready["pid"] = Process.GetCurrentProcess().Id;
            WriteJson(ready);

            string line;
            while ((line = Console.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0) continue;

                string reqId = "";
                try
                {
                    Dictionary<string, object> cmd = Json.Deserialize<Dictionary<string, object>>(line);
                    if (cmd.ContainsKey("id") && cmd["id"] != null)
                    {
                        reqId = cmd["id"].ToString();
                    }
                    Dictionary<string, object> res = HandleCommand(cmd);
                    res["id"] = reqId;
                    WriteJson(res);
                }
                catch (Exception ex)
                {
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["id"] = reqId;
                    err["ok"] = false;
                    err["error"] = ex.Message;
                    WriteJson(err);
                }
            }
        }

        private static void RunHotkeyLoop()
        {
            try
            {
                using (HotkeyWindow win = new HotkeyWindow())
                {
                    // Ctrl+Shift+Space => Toggle hands-free listening
                    bool hk1 = RegisterHotKey(win.Handle, 1, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, 0x20);
                    // Alt+Shift+Space => Quick Dictation trigger
                    bool hk2 = RegisterHotKey(win.Handle, 2, MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, 0x20);
                    // Ctrl+Shift+M => Silence talkback
                    bool hk3 = RegisterHotKey(win.Handle, 3, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, 0x4D);

                    Dictionary<string, object> hkEvt = new Dictionary<string, object>();
                    hkEvt["event"] = "hotkeys_registered";
                    hkEvt["toggleListen"] = hk1 ? "Ctrl+Shift+Space" : "unavailable";
                    hkEvt["quickDictate"] = hk2 ? "Alt+Shift+Space" : "unavailable";
                    hkEvt["stopTalkback"] = hk3 ? "Ctrl+Shift+M" : "unavailable";
                    WriteJson(hkEvt);

                    Application.Run();
                }
            }
            catch (Exception)
            {
            }
        }

        private static void WriteJson(Dictionary<string, object> payload)
        {
            string serialized = Json.Serialize(payload);
            lock (OutLock)
            {
                Console.WriteLine(serialized);
                Console.Out.Flush();
            }
        }

        private static string GetStr(Dictionary<string, object> d, string key, string defVal)
        {
            if (d != null && d.ContainsKey(key) && d[key] != null)
            {
                return d[key].ToString();
            }
            return defVal;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int defVal)
        {
            if (d != null && d.ContainsKey(key) && d[key] != null)
            {
                int v;
                if (Int32.TryParse(d[key].ToString(), out v)) return v;
            }
            return defVal;
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool defVal)
        {
            if (d != null && d.ContainsKey(key) && d[key] != null)
            {
                bool b;
                if (Boolean.TryParse(d[key].ToString(), out b)) return b;
            }
            return defVal;
        }

        private static Dictionary<string, object> HandleCommand(Dictionary<string, object> cmd)
        {
            string type = GetStr(cmd, "cmd", "").ToLowerInvariant();
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;

            if (type == "ping" || type == "stats")
            {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                GlobalMemoryStatusEx(mem);
                ulong totalMb = mem.ullTotalPhys / (1024 * 1024);
                ulong availMb = mem.ullAvailPhys / (1024 * 1024);
                ulong usedMb = totalMb > availMb ? totalMb - availMb : 0;

                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                POINT pt;
                GetCursorPos(out pt);

                IntPtr fg = GetForegroundWindow();
                string fgTitle = ReadWindowTitle(fg);
                string fgProc = ReadWindowProcessName(fg);

                res["totalRamMb"] = totalMb;
                res["freeRamMb"] = availMb;
                res["usedRamMb"] = usedMb;
                res["ramPercent"] = mem.dwMemoryLoad;
                res["screenWidth"] = bounds.Width;
                res["screenHeight"] = bounds.Height;
                res["cursorX"] = pt.X;
                res["cursorY"] = pt.Y;
                res["activeWindowTitle"] = fgTitle;
                res["activeProcess"] = fgProc;
                return res;
            }

            if (type == "windows")
            {
                res["windows"] = ListVisibleWindows();
                return res;
            }

            if (type == "window_action")
            {
                string action = GetStr(cmd, "action", "").ToLowerInvariant();
                string target = GetStr(cmd, "target", "");
                res["detail"] = ExecuteWindowAction(action, target);
                return res;
            }

            if (type == "type_text")
            {
                string text = GetStr(cmd, "text", "");
                bool pressEnter = GetBool(cmd, "pressEnter", false);
                SendUnicodeString(text);
                if (pressEnter)
                {
                    Thread.Sleep(25);
                    TapVirtualKey(0x0D);
                }
                res["typedLength"] = text.Length;
                return res;
            }

            if (type == "shortcut")
            {
                string name = GetStr(cmd, "name", "").ToLowerInvariant();
                res["detail"] = ExecuteShortcut(name);
                return res;
            }

            if (type == "mouse")
            {
                string action = GetStr(cmd, "action", "").ToLowerInvariant();
                int x = GetInt(cmd, "x", 0);
                int y = GetInt(cmd, "y", 0);
                int dx = GetInt(cmd, "dx", 0);
                int dy = GetInt(cmd, "dy", 0);
                int zone = GetInt(cmd, "zone", 0);
                int delta = GetInt(cmd, "delta", 0);
                string button = GetStr(cmd, "button", "left").ToLowerInvariant();
                bool isDouble = GetBool(cmd, "double", false);

                res["detail"] = ExecuteMouse(action, x, y, dx, dy, zone, delta, button, isDouble);
                POINT pt;
                GetCursorPos(out pt);
                res["cursorX"] = pt.X;
                res["cursorY"] = pt.Y;
                return res;
            }

            if (type == "launch_app")
            {
                string target = GetStr(cmd, "target", "");
                string args = GetStr(cmd, "args", "");
                res["detail"] = LaunchApplication(target, args);
                return res;
            }

            if (type == "open_url")
            {
                string url = GetStr(cmd, "url", "");
                if (!url.StartsWith("http://") && !url.StartsWith("https://") && !url.StartsWith("ms-settings:"))
                {
                    url = "https://" + url;
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                res["detail"] = "Opened " + url;
                return res;
            }

            if (type == "list_apps")
            {
                bool refresh = GetBool(cmd, "refresh", false);
                if (CachedStartMenuApps == null || refresh)
                {
                    CachedStartMenuApps = ScanStartMenuApps();
                }
                res["apps"] = CachedStartMenuApps;
                return res;
            }

            if (type == "screenshot")
            {
                string outDir = GetStr(cmd, "outDir", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "VoxPilot"));
                if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
                string fileName = "screenshot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                string fullPath = Path.Combine(outDir, fileName);

                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                using (Bitmap bmp = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(Point.Empty, Point.Empty, bounds.Size);
                    }
                    bmp.Save(fullPath, ImageFormat.Png);
                }
                res["path"] = fullPath;
                res["fileName"] = fileName;
                return res;
            }

            if (type == "voices")
            {
                List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
                using (SpeechSynthesizer synth = new SpeechSynthesizer())
                {
                    foreach (InstalledVoice iv in synth.GetInstalledVoices())
                    {
                        if (!iv.Enabled) continue;
                        VoiceInfo vi = iv.VoiceInfo;
                        Dictionary<string, object> item = new Dictionary<string, object>();
                        item["name"] = vi.Name;
                        item["culture"] = vi.Culture != null ? vi.Culture.Name : "en-US";
                        item["languageName"] = vi.Culture != null ? vi.Culture.DisplayName : "English";
                        item["gender"] = vi.Gender.ToString();
                        item["age"] = vi.Age.ToString();
                        item["description"] = vi.Description;
                        list.Add(item);
                    }
                }
                res["voices"] = list;
                return res;
            }

            if (type == "synthesize_wav")
            {
                string text = GetStr(cmd, "text", "");
                string voiceName = GetStr(cmd, "voiceName", "");
                string culture = GetStr(cmd, "culture", "");
                int rate = GetInt(cmd, "rate", 0);
                int volume = GetInt(cmd, "volume", 100);
                string outPath = GetStr(cmd, "outPath", "");

                if (rate < -10) rate = -10;
                if (rate > 10) rate = 10;
                if (volume < 0) volume = 0;
                if (volume > 100) volume = 100;

                if (String.IsNullOrEmpty(outPath))
                {
                    outPath = Path.Combine(Path.GetTempPath(), "voxpilot_tts_" + Guid.NewGuid().ToString("N") + ".wav");
                }

                string dir = Path.GetDirectoryName(outPath);
                if (!String.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using (SpeechSynthesizer synth = new SpeechSynthesizer())
                {
                    SelectBestVoice(synth, voiceName, culture);
                    synth.Rate = rate;
                    synth.Volume = volume;
                    synth.SetOutputToWaveFile(outPath);
                    synth.Speak(text);
                    synth.SetOutputToNull();
                }

                res["wavPath"] = outPath;
                return res;
            }

            if (type == "speak_direct")
            {
                string text = GetStr(cmd, "text", "");
                string voiceName = GetStr(cmd, "voiceName", "");
                string culture = GetStr(cmd, "culture", "");
                int rate = GetInt(cmd, "rate", 0);
                int volume = GetInt(cmd, "volume", 100);

                if (DirectSynth != null && !String.IsNullOrEmpty(text))
                {
                    DirectSynth.SpeakAsyncCancelAll();
                    SelectBestVoice(DirectSynth, voiceName, culture);
                    DirectSynth.Rate = Math.Max(-10, Math.Min(10, rate));
                    DirectSynth.Volume = Math.Max(0, Math.Min(100, volume));
                    DirectSynth.SpeakAsync(text);
                }
                res["spoken"] = true;
                return res;
            }

            if (type == "stop_speaking")
            {
                if (DirectSynth != null)
                {
                    DirectSynth.SpeakAsyncCancelAll();
                }
                return res;
            }

            if (type == "recognize_wav")
            {
                string wavPath = GetStr(cmd, "wavPath", "");
                string culture = GetStr(cmd, "culture", "");
                if (String.IsNullOrEmpty(wavPath) || !File.Exists(wavPath))
                {
                    res["ok"] = false;
                    res["error"] = "WAV file not found";
                    return res;
                }

                RecognizerInfo chosen = null;
                foreach (RecognizerInfo ri in SpeechRecognitionEngine.InstalledRecognizers())
                {
                    if (chosen == null) chosen = ri;
                    if (!String.IsNullOrEmpty(culture) && ri.Culture != null)
                    {
                        string rc = ri.Culture.Name.ToLowerInvariant();
                        string prefix = culture.Split('-')[0].ToLowerInvariant();
                        if (rc == culture.ToLowerInvariant() || rc.StartsWith(prefix))
                        {
                            chosen = ri;
                            break;
                        }
                    }
                }

                if (chosen == null)
                {
                    res["ok"] = false;
                    res["error"] = "No offline Windows speech recognizer pack installed";
                    return res;
                }

                using (SpeechRecognitionEngine sre = new SpeechRecognitionEngine(chosen))
                {
                    sre.LoadGrammar(new DictationGrammar());
                    sre.SetInputToWaveFile(wavPath);
                    StringBuilder transcript = new StringBuilder();
                    float confSum = 0f;
                    int segs = 0;
                    while (true)
                    {
                        RecognitionResult rr = sre.Recognize();
                        if (rr == null) break;
                        if (!String.IsNullOrEmpty(rr.Text))
                        {
                            if (transcript.Length > 0) transcript.Append(" ");
                            transcript.Append(rr.Text);
                            confSum += rr.Confidence;
                            segs++;
                        }
                    }
                    res["text"] = transcript.ToString();
                    res["language"] = chosen.Culture != null ? chosen.Culture.Name : "en-US";
                    res["confidence"] = segs > 0 ? (confSum / segs) : 0f;
                }
                return res;
            }

            res["ok"] = false;
            res["error"] = "Unknown bridge command: " + type;
            return res;
        }

        private static void SelectBestVoice(SpeechSynthesizer synth, string voiceName, string culture)
        {
            if (!String.IsNullOrEmpty(voiceName))
            {
                foreach (InstalledVoice iv in synth.GetInstalledVoices())
                {
                    if (iv.Enabled && iv.VoiceInfo.Name.IndexOf(voiceName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        synth.SelectVoice(iv.VoiceInfo.Name);
                        return;
                    }
                }
            }
            if (!String.IsNullOrEmpty(culture))
            {
                string langPrefix = culture.Split('-')[0].ToLowerInvariant();
                foreach (InstalledVoice iv in synth.GetInstalledVoices())
                {
                    if (iv.Enabled && iv.VoiceInfo.Culture != null)
                    {
                        string c = iv.VoiceInfo.Culture.Name.ToLowerInvariant();
                        if (c == culture.ToLowerInvariant() || c.StartsWith(langPrefix))
                        {
                            synth.SelectVoice(iv.VoiceInfo.Name);
                            return;
                        }
                    }
                }
            }
        }

        private static string ReadWindowTitle(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            int len = GetWindowTextLength(hWnd);
            if (len <= 0) return "";
            StringBuilder sb = new StringBuilder(len + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ReadWindowProcessName(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0) return "";
                Process p = Process.GetProcessById((int)pid);
                return p.ProcessName;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static List<Dictionary<string, object>> ListVisibleWindows()
        {
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            IntPtr fg = GetForegroundWindow();

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                string title = ReadWindowTitle(hWnd).Trim();
                if (String.IsNullOrEmpty(title) || title == "Program Manager") return true;

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                string procName = "";
                try
                {
                    if (pid > 0) procName = Process.GetProcessById((int)pid).ProcessName;
                }
                catch (Exception) { }

                Dictionary<string, object> w = new Dictionary<string, object>();
                w["hwnd"] = hWnd.ToInt64().ToString();
                w["title"] = title;
                w["process"] = procName;
                w["pid"] = pid;
                w["minimized"] = IsIconic(hWnd);
                w["maximized"] = IsZoomed(hWnd);
                w["active"] = (hWnd == fg);
                items.Add(w);
                return true;
            }, IntPtr.Zero);

            return items;
        }

        private static IntPtr ResolveTargetWindow(string target)
        {
            if (String.IsNullOrEmpty(target))
            {
                return GetForegroundWindow();
            }

            long rawHwnd;
            if (Int64.TryParse(target, out rawHwnd) && rawHwnd > 0)
            {
                return new IntPtr(rawHwnd);
            }

            string needle = target.ToLowerInvariant().Trim();
            IntPtr found = IntPtr.Zero;

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                string title = ReadWindowTitle(hWnd);
                string proc = ReadWindowProcessName(hWnd);
                if ((!String.IsNullOrEmpty(title) && title.ToLowerInvariant().Contains(needle)) ||
                    (!String.IsNullOrEmpty(proc) && proc.ToLowerInvariant().Contains(needle)))
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            return found != IntPtr.Zero ? found : GetForegroundWindow();
        }

        private static string ExecuteWindowAction(string action, string target)
        {
            if (action == "show_desktop")
            {
                KeyChord(0x5B, 0x44); // Win + D
                return "Toggled desktop view";
            }
            if (action == "alt_tab" || action == "switch_window")
            {
                KeyChord(0x12, 0x09); // Alt + Tab
                return "Switched active window";
            }

            IntPtr hWnd = ResolveTargetWindow(target);
            if (hWnd == IntPtr.Zero) return "No matching window found";

            string title = ReadWindowTitle(hWnd);
            Rectangle work = Screen.PrimaryScreen.WorkingArea;

            if (action == "focus")
            {
                if (IsIconic(hWnd)) ShowWindow(hWnd, SW_RESTORE);
                SetForegroundWindow(hWnd);
                return "Focused " + title;
            }
            if (action == "minimize")
            {
                ShowWindow(hWnd, SW_SHOWMINIMIZED);
                return "Minimized " + title;
            }
            if (action == "maximize")
            {
                ShowWindow(hWnd, SW_SHOWMAXIMIZED);
                SetForegroundWindow(hWnd);
                return "Maximized " + title;
            }
            if (action == "restore")
            {
                ShowWindow(hWnd, SW_RESTORE);
                SetForegroundWindow(hWnd);
                return "Restored " + title;
            }
            if (action == "close")
            {
                PostMessage(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return "Closed " + title;
            }
            if (action == "snap_left")
            {
                ShowWindow(hWnd, SW_RESTORE);
                MoveWindow(hWnd, work.Left, work.Top, work.Width / 2, work.Height, true);
                SetForegroundWindow(hWnd);
                return "Snapped " + title + " left";
            }
            if (action == "snap_right")
            {
                ShowWindow(hWnd, SW_RESTORE);
                MoveWindow(hWnd, work.Left + (work.Width / 2), work.Top, work.Width / 2, work.Height, true);
                SetForegroundWindow(hWnd);
                return "Snapped " + title + " right";
            }
            if (action == "snap_top")
            {
                ShowWindow(hWnd, SW_RESTORE);
                MoveWindow(hWnd, work.Left, work.Top, work.Width, work.Height / 2, true);
                SetForegroundWindow(hWnd);
                return "Snapped " + title + " top";
            }
            if (action == "snap_bottom")
            {
                ShowWindow(hWnd, SW_RESTORE);
                MoveWindow(hWnd, work.Left, work.Top + (work.Height / 2), work.Width, work.Height / 2, true);
                SetForegroundWindow(hWnd);
                return "Snapped " + title + " bottom";
            }
            if (action == "always_on_top")
            {
                SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                return "Pinned " + title + " on top";
            }
            if (action == "unpin_top")
            {
                SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                return "Unpinned " + title;
            }

            return "Completed window action: " + action;
        }

        private static void SendUnicodeString(string text)
        {
            if (String.IsNullOrEmpty(text)) return;
            List<INPUT> inputs = new List<INPUT>(text.Length * 2);
            foreach (char ch in text)
            {
                INPUT down = new INPUT();
                down.type = INPUT_KEYBOARD;
                down.U.ki.wVk = 0;
                down.U.ki.wScan = (ushort)ch;
                down.U.ki.dwFlags = KEYEVENTF_UNICODE;
                inputs.Add(down);

                INPUT up = new INPUT();
                up.type = INPUT_KEYBOARD;
                up.U.ki.wVk = 0;
                up.U.ki.wScan = (ushort)ch;
                up.U.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
                inputs.Add(up);
            }
            INPUT[] arr = inputs.ToArray();
            SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void TapVirtualKey(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static void KeyChord(byte mod, byte key)
        {
            keybd_event(mod, 0, 0, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(mod, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static void KeyChord3(byte mod1, byte mod2, byte key)
        {
            keybd_event(mod1, 0, 0, UIntPtr.Zero);
            keybd_event(mod2, 0, 0, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            Thread.Sleep(15);
            keybd_event(mod2, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(mod1, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static string ExecuteShortcut(string name)
        {
            const byte VK_CONTROL = 0x11;
            const byte VK_SHIFT = 0x10;
            const byte VK_MENU = 0x12; // Alt
            const byte VK_LWIN = 0x5B;

            switch (name)
            {
                case "copy": KeyChord(VK_CONTROL, 0x43); return "Copied selection";
                case "paste": KeyChord(VK_CONTROL, 0x56); return "Pasted clipboard";
                case "cut": KeyChord(VK_CONTROL, 0x58); return "Cut selection";
                case "undo": KeyChord(VK_CONTROL, 0x5A); return "Undid last change";
                case "redo": KeyChord(VK_CONTROL, 0x59); return "Redid change";
                case "save": KeyChord(VK_CONTROL, 0x53); return "Saved file";
                case "select_all": KeyChord(VK_CONTROL, 0x41); return "Selected all";
                case "find": KeyChord(VK_CONTROL, 0x46); return "Opened find";
                case "new_tab": KeyChord(VK_CONTROL, 0x54); return "Opened new tab";
                case "close_tab": KeyChord(VK_CONTROL, 0x57); return "Closed tab";
                case "reopen_tab": KeyChord3(VK_CONTROL, VK_SHIFT, 0x54); return "Reopened closed tab";
                case "next_tab": KeyChord(VK_CONTROL, 0x09); return "Switched to next tab";
                case "prev_tab": KeyChord3(VK_CONTROL, VK_SHIFT, 0x09); return "Switched to previous tab";
                case "refresh": TapVirtualKey(0x74); return "Refreshed view"; // F5
                case "zoom_in": KeyChord(VK_CONTROL, 0xBB); return "Zoomed in";
                case "zoom_out": KeyChord(VK_CONTROL, 0xBD); return "Zoomed out";
                case "zoom_reset": KeyChord(VK_CONTROL, 0x30); return "Reset zoom";
                case "enter": TapVirtualKey(0x0D); return "Pressed Enter";
                case "escape": TapVirtualKey(0x1B); return "Pressed Escape";
                case "tab": TapVirtualKey(0x09); return "Pressed Tab";
                case "space": TapVirtualKey(0x20); return "Pressed Space";
                case "backspace": TapVirtualKey(0x08); return "Pressed Backspace";
                case "delete": TapVirtualKey(0x2E); return "Pressed Delete";
                case "up": TapVirtualKey(0x26); return "Moved up";
                case "down": TapVirtualKey(0x28); return "Moved down";
                case "left": TapVirtualKey(0x25); return "Moved left";
                case "right": TapVirtualKey(0x27); return "Moved right";
                case "page_up": TapVirtualKey(0x21); return "Paged up";
                case "page_down": TapVirtualKey(0x22); return "Paged down";
                case "home": TapVirtualKey(0x24); return "Jumped to start";
                case "end": TapVirtualKey(0x23); return "Jumped to end";
                case "volume_up":
                    TapVirtualKey(0xAF); TapVirtualKey(0xAF); TapVirtualKey(0xAF);
                    return "Turned volume up";
                case "volume_down":
                    TapVirtualKey(0xAE); TapVirtualKey(0xAE); TapVirtualKey(0xAE);
                    return "Turned volume down";
                case "volume_mute":
                    TapVirtualKey(0xAD);
                    return "Toggled mute";
                case "media_play_pause":
                    TapVirtualKey(0xB3);
                    return "Toggled media playback";
                case "media_next":
                    TapVirtualKey(0xB0);
                    return "Skipped to next track";
                case "media_prev":
                    TapVirtualKey(0xB1);
                    return "Returned to previous track";
                case "desktop_left":
                    KeyChord3(VK_LWIN, VK_CONTROL, 0x25);
                    return "Switched to left virtual desktop";
                case "desktop_right":
                    KeyChord3(VK_LWIN, VK_CONTROL, 0x27);
                    return "Switched to right virtual desktop";
                case "task_view":
                    KeyChord(VK_LWIN, 0x09);
                    return "Opened Windows Task View";
                case "start_menu":
                    TapVirtualKey(VK_LWIN);
                    return "Opened Start Menu";
                case "file_explorer":
                    KeyChord(VK_LWIN, 0x45);
                    return "Opened File Explorer";
                case "settings":
                    KeyChord(VK_LWIN, 0x49);
                    return "Opened Windows Settings";
                case "lock_pc":
                    LockWorkStation();
                    return "Locked workstation";
                case "switch_window":
                    KeyChord(VK_MENU, 0x09);
                    return "Switched active window";
                default:
                    return "Unknown shortcut: " + name;
            }
        }

        private static string ExecuteMouse(string action, int x, int y, int dx, int dy, int zone, int delta, string button, bool isDouble)
        {
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            POINT cur;
            GetCursorPos(out cur);

            if (action == "move_rel")
            {
                int nx = Math.Max(0, Math.Min(screen.Width - 1, cur.X + dx));
                int ny = Math.Max(0, Math.Min(screen.Height - 1, cur.Y + dy));
                SetCursorPos(nx, ny);
                return String.Format("Moved cursor to ({0}, {1})", nx, ny);
            }
            if (action == "move_abs")
            {
                int nx = Math.Max(0, Math.Min(screen.Width - 1, x));
                int ny = Math.Max(0, Math.Min(screen.Height - 1, y));
                SetCursorPos(nx, ny);
                return String.Format("Moved cursor to ({0}, {1})", nx, ny);
            }
            if (action == "move_zone" || action == "click_zone")
            {
                if (zone < 1 || zone > 9) zone = 5;
                int col = (zone - 1) % 3;
                int row = (zone - 1) / 3;
                int zx = (int)((col + 0.5) * (screen.Width / 3.0));
                int zy = (int)((row + 0.5) * (screen.Height / 3.0));
                SetCursorPos(zx, zy);
                if (action == "click_zone")
                {
                    Thread.Sleep(25);
                    PerformMouseClick("left", false);
                    return String.Format("Clicked screen zone {0} ({1}, {2})", zone, zx, zy);
                }
                return String.Format("Moved cursor to screen zone {0} ({1}, {2})", zone, zx, zy);
            }
            if (action == "center")
            {
                int cx = screen.Width / 2;
                int cy = screen.Height / 2;
                SetCursorPos(cx, cy);
                return "Centered mouse cursor";
            }
            if (action == "click")
            {
                PerformMouseClick(button, isDouble);
                if (isDouble) return "Double-clicked " + button + " button";
                return "Clicked " + button + " button";
            }
            if (action == "scroll")
            {
                int amount = delta != 0 ? delta : -360;
                mouse_event(MOUSEEVENTF_WHEEL, 0, 0, amount, UIntPtr.Zero);
                return amount > 0 ? "Scrolled up" : "Scrolled down";
            }
            return "Completed mouse action";
        }

        private static void PerformMouseClick(string button, bool isDouble)
        {
            uint downFlag = MOUSEEVENTF_LEFTDOWN;
            uint upFlag = MOUSEEVENTF_LEFTUP;
            if (button == "right")
            {
                downFlag = MOUSEEVENTF_RIGHTDOWN;
                upFlag = MOUSEEVENTF_RIGHTUP;
            }
            else if (button == "middle")
            {
                downFlag = MOUSEEVENTF_MIDDLEDOWN;
                upFlag = MOUSEEVENTF_MIDDLEUP;
            }

            mouse_event(downFlag, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(20);
            mouse_event(upFlag, 0, 0, 0, UIntPtr.Zero);

            if (isDouble)
            {
                Thread.Sleep(60);
                mouse_event(downFlag, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(20);
                mouse_event(upFlag, 0, 0, 0, UIntPtr.Zero);
            }
        }

        private static string LaunchApplication(string target, string args)
        {
            if (String.IsNullOrEmpty(target)) return "No application specified";
            string key = target.Trim().ToLowerInvariant();

            Dictionary<string, string> builtIns = new Dictionary<string, string>();
            builtIns["notepad"] = "notepad.exe";
            builtIns["calculator"] = "calc.exe";
            builtIns["calc"] = "calc.exe";
            builtIns["paint"] = "mspaint.exe";
            builtIns["explorer"] = "explorer.exe";
            builtIns["file explorer"] = "explorer.exe";
            builtIns["files"] = "explorer.exe";
            builtIns["task manager"] = "taskmgr.exe";
            builtIns["taskmgr"] = "taskmgr.exe";
            builtIns["terminal"] = "wt.exe";
            builtIns["command prompt"] = "cmd.exe";
            builtIns["cmd"] = "cmd.exe";
            builtIns["powershell"] = "powershell.exe";
            builtIns["control panel"] = "control.exe";
            builtIns["settings"] = "ms-settings:";
            builtIns["wifi settings"] = "ms-settings:network-wifi";
            builtIns["bluetooth settings"] = "ms-settings:bluetooth";
            builtIns["sound settings"] = "ms-settings:sound";
            builtIns["display settings"] = "ms-settings:display";
            builtIns["snipping tool"] = "snippingtool.exe";
            builtIns["magnifier"] = "magnify.exe";
            builtIns["on screen keyboard"] = "osk.exe";
            builtIns["browser"] = "https://www.google.com";
            builtIns["edge"] = "msedge.exe";
            builtIns["microsoft edge"] = "msedge.exe";
            builtIns["downloads"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            builtIns["documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            builtIns["desktop"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            builtIns["pictures"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

            string resolved = null;
            if (builtIns.ContainsKey(key))
            {
                resolved = builtIns[key];
            }
            else
            {
                if (CachedStartMenuApps == null)
                {
                    CachedStartMenuApps = ScanStartMenuApps();
                }
                foreach (Dictionary<string, object> app in CachedStartMenuApps)
                {
                    string appName = app["name"].ToString().ToLowerInvariant();
                    if (appName == key || appName.Contains(key) || key.Contains(appName))
                    {
                        resolved = app["path"].ToString();
                        target = app["name"].ToString();
                        break;
                    }
                }
            }

            if (resolved == null) resolved = target;

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = resolved;
            if (!String.IsNullOrEmpty(args)) psi.Arguments = args;
            psi.UseShellExecute = true;
            Process.Start(psi);
            return "Launched " + target;
        }

        private static List<Dictionary<string, object>> ScanStartMenuApps()
        {
            List<Dictionary<string, object>> apps = new List<Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            };

            foreach (string root in roots)
            {
                if (String.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    string[] files = Directory.GetFiles(root, "*.lnk", SearchOption.AllDirectories);
                    foreach (string f in files)
                    {
                        string name = Path.GetFileNameWithoutExtension(f);
                        if (String.IsNullOrEmpty(name)) continue;
                        string lower = name.ToLowerInvariant();
                        if (lower.Contains("uninstall") || lower.Contains("readme") || lower.Contains("help")) continue;
                        if (seen.Contains(name)) continue;
                        seen.Add(name);

                        Dictionary<string, object> entry = new Dictionary<string, object>();
                        entry["name"] = name;
                        entry["path"] = f;
                        apps.Add(entry);
                    }
                }
                catch (Exception)
                {
                }
            }

            return apps;
        }
    }
}
