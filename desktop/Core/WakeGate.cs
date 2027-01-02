namespace VoxPilot.Core;

/// <summary>
/// Decides which sounds are worth checking for the wake phrase while VoxPilot sleeps.
///
/// Earlier versions ran full speech recognition on everything the microphone picked up in standby, so a TV or
/// a meeting kept a laptop CPU busy for hours. Now only the opening seconds of a phrase that follows a short pause are
/// checked, with a tiny detector (src/wake.js), and continuous talk runs out of its budget quickly: fewer checks also
/// mean fewer chances to wake up by mistake. A short phrase on its own ("Hey Pilot") is always checked, so a noisy room
/// never makes VoxPilot deaf.
/// </summary>
public sealed class WakeGate
{
    /// <summary>Audio passed to the wake check. Every wake phrase fits in this.</summary>
    public const int OpeningMs = 2600;

    /// <summary>A wake phrase with a short command, including the silence that ends it.</summary>
    public const int BriefMs = 3600;

    private const int MinVoicedMs = 250;
    private const int QuietBeforeMs = 350;
    private const int ShortPhraseMs = 2400;

    private double _tokens;
    private long _lastRefill = -1;

    /// <summary>Checks of longer speech per minute. Lower on battery.</summary>
    public int ChecksPerMinute { get; set; } = 12;

    public bool ShouldCheck(SpeechPhrase phrase, long nowMs)
    {
        Refill(nowMs);
        if (phrase.VoicedMs < MinVoicedMs) return false;

        // The phrase on its own, or phrase plus a short command.
        if (phrase.DurationMs <= ShortPhraseMs) { _tokens = Math.Max(0, _tokens - 1); return true; }

        // The opening of something longer. People pause before addressing an assistant; running talk does not.
        if (phrase.QuietBeforeMs < QuietBeforeMs || _tokens < 1) return false;
        _tokens -= 1;
        return true;
    }

    /// <summary>The part of the phrase the wake check needs.</summary>
    public static short[] Opening(SpeechPhrase phrase)
    {
        int max = SpeechSegmenter.SampleRate * OpeningMs / 1000;
        return phrase.Samples.Length <= max ? phrase.Samples : phrase.Samples[..max];
    }

    private void Refill(long nowMs)
    {
        int cap = Math.Max(2, ChecksPerMinute / 2);
        if (_lastRefill < 0) _tokens = cap;
        else _tokens = Math.Min(cap, _tokens + (nowMs - _lastRefill) * ChecksPerMinute / 60000.0);
        _lastRefill = nowMs;
    }
}
