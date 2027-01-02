namespace VoxPilot.Core;

/// <summary>A keyboard shortcut such as "Ctrl+Shift+Space", parsed for RegisterHotKey.</summary>
public sealed record HotkeySpec(uint Modifiers, uint VirtualKey, string Text)
{
    public const uint Alt = 1, Control = 2, Shift = 4, Win = 8;

    /// <summary>Offered in Settings. All reachable on a compact laptop keyboard without Fn.</summary>
    public static readonly string[] Presets =
    [
        "Ctrl+Shift+Space", "Ctrl+Alt+Space", "Ctrl+Alt+V", "Win+Alt+V", "Ctrl+Shift+F9",
    ];

    public static bool TryParse(string? text, out HotkeySpec spec)
    {
        spec = new HotkeySpec(0, 0, "");
        if (string.IsNullOrWhiteSpace(text)) return false;
        uint mods = 0, key = 0;
        foreach (string part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= Control; continue;
                case "shift": mods |= Shift; continue;
                case "alt": mods |= Alt; continue;
                case "win" or "windows": mods |= Win; continue;
            }
            if (key != 0) return false;
            key = KeyCode(part);
            if (key == 0) return false;
        }
        // A bare key would take it away from every other app.
        if (mods == 0 || key == 0) return false;
        spec = new HotkeySpec(mods, key, text.Trim());
        return true;
    }

    private static uint KeyCode(string name)
    {
        string n = name.ToUpperInvariant();
        if (n == "SPACE") return 0x20;
        if (n.Length == 1 && (n[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')) return n[0];
        if (n[0] == 'F' && int.TryParse(n.AsSpan(1), out int f) && f is >= 1 and <= 24) return (uint)(0x70 + f - 1);
        return 0;
    }
}
