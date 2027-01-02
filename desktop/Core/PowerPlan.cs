namespace VoxPilot.Core;

/// <summary>What the laptop has to work with right now.</summary>
public sealed record MachineState(
    int TotalRamMb,
    int LogicalCores,
    bool HasBattery,
    bool OnBattery,
    bool BatterySaver,
    int BatteryPercent);

public enum PowerTier { Full, Balanced, Saver }

/// <summary>
/// Settings that follow the hardware and the power source. Recomputed when the charger is plugged in or out, so
/// the same install runs well on a 4 GB notebook on battery and on a 32 GB workstation at a dock.
/// </summary>
public sealed record PowerPlan(
    PowerTier Tier,
    int RecognitionThreads,
    int WakeChecksPerMinute,
    int AwakeSeconds,
    bool Animations,
    int WaveformIntervalMs,
    int UnloadModelAfterSeconds,
    bool UseNeuralVoice)
{
    public static PowerPlan For(MachineState m, bool adaptToPower = true)
    {
        int cores = Math.Max(1, m.LogicalCores);
        bool lowRam = m.TotalRamMb > 0 && m.TotalRamMb < 7000;

        PowerTier tier = PowerTier.Full;
        if (adaptToPower && m.HasBattery && m.OnBattery) tier = PowerTier.Balanced;
        if (adaptToPower && (m.BatterySaver || (m.HasBattery && m.OnBattery && m.BatteryPercent is >= 0 and <= 20))) tier = PowerTier.Saver;

        // Whisper latency depends mostly on threads, but using every core freezes the app you are talking to.
        int threads = tier switch
        {
            PowerTier.Full => Math.Clamp(cores - 2, 2, 8),
            PowerTier.Balanced => Math.Clamp(cores / 2, 2, 4),
            _ => 2,
        };

        return new PowerPlan(
            tier,
            RecognitionThreads: Math.Min(threads, Math.Max(1, cores)),
            WakeChecksPerMinute: tier switch { PowerTier.Full => 30, PowerTier.Balanced => 20, _ => 10 },
            AwakeSeconds: tier switch { PowerTier.Full => 15, PowerTier.Balanced => 10, _ => 8 },
            Animations: tier != PowerTier.Saver,
            WaveformIntervalMs: tier switch { PowerTier.Full => 50, PowerTier.Balanced => 80, _ => 140 },
            // A loaded model costs memory, not battery. Give it back sooner when memory is tight.
            UnloadModelAfterSeconds: lowRam ? 120 : tier == PowerTier.Full ? 1800 : 600,
            UseNeuralVoice: !lowRam && tier != PowerTier.Saver);
    }

    /// <summary>The speech model that suits this machine. Bigger ones stay a choice, never a surprise download.</summary>
    public static string RecommendedModel(MachineState m, bool englishOnly)
    {
        bool weak = (m.TotalRamMb > 0 && m.TotalRamMb < 5000) || m.LogicalCores <= 2;
        // Whisper Tiny is fine for English, but too inaccurate for Slovenian and other smaller languages.
        return weak && englishOnly ? "whisper-tiny" : "whisper-base";
    }

    /// <summary>Parakeet needs about 1.5 GB of memory while loaded, so only offer it where that is harmless.</summary>
    public static bool CanRunParakeet(MachineState m) => m.TotalRamMb >= 11000 && m.LogicalCores >= 6;
}
