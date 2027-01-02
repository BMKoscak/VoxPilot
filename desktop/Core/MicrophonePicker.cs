namespace VoxPilot.Core;

public sealed record MicrophoneDevice(int Id, string Name);

/// <summary>
/// Picks the microphone to open. Devices are remembered by name, because Windows renumbers them whenever a
/// headset or dock is connected.
/// </summary>
public static class MicrophonePicker
{
    public const int SystemDefault = -1;

    private static readonly string[] BluetoothHints = ["hands-free", "handsfree", "hands free", "bluetooth", "airpods", "buds", "ag audio"];
    private static readonly string[] BuiltInHints = ["microphone array", "internal", "built-in", "builtin", "realtek", "intel", "vgrajen", "notranji"];

    /// <param name="wantedName">Name saved in settings; empty for "automatic".</param>
    /// <param name="defaultName">Name of the current Windows default microphone, when known.</param>
    /// <param name="avoidBluetooth">
    /// Opening a Bluetooth headset's microphone drops its music to phone quality. In automatic mode the laptop's own
    /// microphone is used instead, when there is one.
    /// </param>
    public static int Pick(IReadOnlyList<MicrophoneDevice> devices, string? wantedName, string? defaultName, bool avoidBluetooth)
    {
        if (!string.IsNullOrWhiteSpace(wantedName))
        {
            var exact = devices.FirstOrDefault(d => SameName(d.Name, wantedName));
            if (exact != null) return exact.Id;
            // The chosen microphone is unplugged: use the default until it comes back.
        }

        if (avoidBluetooth && !string.IsNullOrWhiteSpace(defaultName) && IsBluetooth(defaultName))
        {
            var builtIn = devices.FirstOrDefault(d => IsBuiltIn(d.Name));
            if (builtIn != null) return builtIn.Id;
        }
        return SystemDefault;
    }

    /// <summary>Windows cuts these names at 31 characters, so the longer one may only start with the other.</summary>
    public static bool SameName(string a, string b)
    {
        a = a.Trim(); b = b.Trim();
        if (a.Length == 0 || b.Length == 0) return false;
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        int min = Math.Min(a.Length, b.Length);
        return min >= 30 && a[..min].Equals(b[..min], StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBluetooth(string name) => BluetoothHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

    public static bool IsBuiltIn(string name) =>
        !IsBluetooth(name) && BuiltInHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));
}
