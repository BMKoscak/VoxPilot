using VoxPilot.Models;

namespace VoxPilot.Core;

/// <summary>What the user is doing right now: which app, and whether the cursor is in a text field.</summary>
public sealed class FocusContextInfo
{
    public IntPtr Hwnd { get; set; }
    public string WindowTitle { get; set; } = "Desktop";
    public string ProcessName { get; set; } = "explorer";
    public bool IsTextInputFocused { get; set; }
    public string FocusedControlLabel { get; set; } = "";
}

public sealed record BatteryInfo(bool Present, int Percent, bool PluggedIn, int SecondsLeft);

public enum UndoKind { Typing, Window, Create }

/// <summary>How to take back the last action, offered as a button on the pill.</summary>
public sealed record UndoStep(UndoKind Kind, Func<bool> Run);

/// <summary>Windows refuses simulated input to apps that run as administrator.</summary>
public sealed class InputBlockedException : InvalidOperationException
{
    public InputBlockedException() : base("This app runs as administrator, so Windows blocks voice input to it.") { }
}

/// <summary>Every effect the command brain can have on the computer. Replaced by a recorder in tests.</summary>
public interface ISystemActions
{
    DiscoveredApp? FindBestMatchingApp(string spokenQuery, bool allowSoundAlike = false);
    string LaunchDiscoveredApp(DiscoveredApp app);
    void OpenTarget(string target);
    void RunShellCommand(string command);

    void TypeUnicodeString(string text, bool pressEnter = false);
    void TypeIntoNextWindow(string text);
    bool ScratchLastDictation(out int erasedChars);
    string ExecuteShortcut(string name);

    string ExecuteWindowCommand(string action, string target = "");
    string CloseActiveApp();
    string CloseAppByName(string query);
    string CloseTabs(int count);
    string CloseAllTabs();
    void EnsureExternalWindowFocused();

    bool ClickBadgeNumber(int number, out string summary);
    bool TryClickElementByName(string spokenTarget, out string summary);
    bool TryClickLinkByText(string spokenText, out string summary);
    string ClickLinkByIndex(int index, bool resultsOnly);
    void PerformMouseClick(string button = "left", bool isDouble = false);
    void ScrollMouse(int delta);
    string ExecuteMouseZone(int zone, bool click);
    string MoveMouseSmooth(int dx, int dy);
    string MoveMouseToNamedPosition(string where);

    string CreateNewFolder(string folderName, bool onDesktop = false, bool openAfter = true);
    string CreateNewFileOrDocument(string rawName, string initialContent = "", bool onDesktop = false);
    string CaptureScreenshot();
    string TakeCameraPhoto();
    BatteryInfo ReadBattery();
}
