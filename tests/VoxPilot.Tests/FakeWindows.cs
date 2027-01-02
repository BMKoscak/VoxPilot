using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;

/// <summary>Records what the brain asks Windows to do.</summary>
internal sealed class FakeWindows : ISystemActions
{
    private readonly List<DiscoveredApp> _apps =
    [
        App("Google Chrome"), App("Word"), App("Excel"), App("Spotify"), App("Notepad"), App("Calculator"), App("File Explorer"), App("Visual Studio Code", "code, koda"),
    ];

    public List<string> Calls { get; } = [];
    public string Last => Calls.Count > 0 ? Calls[^1] : "";

    private static DiscoveredApp App(string name, string nick = "") => new() { Key = name, Name = name, LaunchTarget = name, CustomNicknames = nick };

    private string Log(string call, string result = "ok") { Calls.Add(call); return result; }

    public DiscoveredApp? FindBestMatchingApp(string q, bool allowSoundAlike = false) => AppMatcher.Find(_apps, q, allowSoundAlike);

    public string LaunchDiscoveredApp(DiscoveredApp app) => Log($"launch {app.Name}", $"Opened {app.Name}");
    public void OpenTarget(string target)
    {
        if (!target.Contains('.') && !target.Contains(':')) throw new InvalidOperationException("no such program");
        Log($"open {target}");
    }
    public void RunShellCommand(string command) => Log($"shell {command}");
    public void TypeUnicodeString(string text, bool pressEnter = false) => Log($"type {text}");
    public void TypeIntoNextWindow(string text) => Log($"type-next {text}");
    public bool ScratchLastDictation(out int erasedChars) { erasedChars = 5; Log("scratch"); return true; }
    public string ExecuteShortcut(string name) => Log($"key {name}", name);
    public string ExecuteWindowCommand(string action, string target = "") => Log($"window {action} {target}".Trim(), action);
    public string CloseActiveApp() => Log("close-app");
    public string CloseAppByName(string query) => Log($"close-app {query}", $"Closed {query}");
    public string CloseTabs(int count) => Log($"close-tabs {count}", "Closed tab");
    public string CloseAllTabs() => Log("close-all-tabs");
    public void EnsureExternalWindowFocused() { }
    public bool ClickBadgeNumber(int number, out string summary) { summary = Log($"badge {number}"); return true; }
    public bool TryClickElementByName(string spokenTarget, out string summary) { summary = ""; return false; }
    public bool TryClickLinkByText(string spokenText, out string summary) { summary = ""; return false; }
    public string ClickLinkByIndex(int index, bool resultsOnly) => Log($"link {index}", $"Opened link {index}");
    public void PerformMouseClick(string button = "left", bool isDouble = false) => Log($"click {button}{(isDouble ? " double" : "")}");
    public void ScrollMouse(int delta) => Log($"scroll {(delta < 0 ? "down" : "up")}");
    public string ExecuteMouseZone(int zone, bool click) => Log($"zone {zone}");
    public string MoveMouseSmooth(int dx, int dy) => Log($"mouse {Math.Sign(dx)} {Math.Sign(dy)}");
    public string MoveMouseToNamedPosition(string where) => Log($"mouse-to {where}");
    public string CreateNewFolder(string folderName, bool onDesktop = false, bool openAfter = true) => Log($"folder {folderName}", $"/docs/{folderName}");
    public string CreateNewFileOrDocument(string rawName, string initialContent = "", bool onDesktop = false) => Log($"file {rawName}", $"/docs/{rawName}");
    public string CaptureScreenshot() => Log("screenshot");
    public string TakeCameraPhoto() => Log("photo");
    public BatteryInfo ReadBattery() => new(true, 64, false, 7200);
}
