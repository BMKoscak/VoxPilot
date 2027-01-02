namespace VoxPilot.Core;

/// <summary>One phrase cut out of the microphone stream.</summary>
/// <param name="Samples">16 kHz mono PCM, including a short pre-roll.</param>
/// <param name="VoicedMs">How much of it was actually above the speech gate.</param>
/// <param name="QuietBeforeMs">How long it was quiet before the phrase began.</param>
/// <param name="Gate">The level that counted as speech.</param>
public sealed record SpeechPhrase(short[] Samples, int VoicedMs, int QuietBeforeMs, double Gate = 0.015)
{
    public int DurationMs => Samples.Length * 1000 / SpeechSegmenter.SampleRate;

    /// <summary>What was said after this point: the command that follows the wake phrase.</summary>
    public SpeechPhrase After(int ms)
    {
        int from = Math.Clamp(ms * (SpeechSegmenter.SampleRate / 1000), 0, Samples.Length);
        var rest = Samples[from..];
        int voiced = 0;
        for (int at = 0; at + SpeechSegmenter.SamplesPerFrame <= rest.Length; at += SpeechSegmenter.SamplesPerFrame)
            if (SpeechSegmenter.Rms(rest.AsSpan(at, SpeechSegmenter.SamplesPerFrame)) >= Gate) voiced += SpeechSegmenter.FrameMs;
        return new SpeechPhrase(rest, voiced, 0, Gate);
    }
}

/// <summary>
/// Turns a stream of microphone frames into phrases. Pure logic without any Windows calls, so it can be tested
/// with synthetic audio. The speech gate follows the noise in the room: a laptop fan, traffic or keyboard
/// noise raises it, silence lowers it again.
/// </summary>
public sealed class SpeechSegmenter
{
    public const int SampleRate = 16000;
    public const int FrameMs = 50;
    public const int SamplesPerFrame = SampleRate * FrameMs / 1000;

    private const int PreRollFrames = 6;        // 300 ms, so the first consonant is not cut off
    private const int StartFrames = 2;          // ~100 ms of sound before a phrase starts: ignores key clicks
    private const int MinVoicedFrames = 4;      // 200 ms: ignores knocks and coughs
    private const int MaxPhraseFrames = 300;    // 15 s

    private readonly Queue<short[]> _preRoll = new();
    private readonly List<short[]> _phrase = [];
    private double _noiseFloor;
    private int _loudRun, _voicedFrames, _silentFrames, _quietFrames;
    private bool _earlyRaised;

    /// <summary>User sensitivity: the lowest level that can count as speech.</summary>
    public double Threshold { get; set; } = 0.015;

    /// <summary>Silence that ends a phrase.</summary>
    public int EndSilenceMs { get; set; } = 520;

    /// <summary>
    /// When above 0, <see cref="PhraseOpening"/> fires once this much of a phrase has been heard, so a wake
    /// phrase at the start of a long sentence is recognised without waiting for the end.
    /// </summary>
    public int OpeningMs { get; set; }

    public bool InSpeech { get; private set; }

    /// <summary>The level that currently counts as speech (for the meter in Settings).</summary>
    public double Gate => Math.Max(Math.Max(0.004, Threshold), _noiseFloor * 3.0);

    public event Action<bool>? SpeechChanged;
    public event Action<SpeechPhrase>? PhraseCompleted;
    public event Action<SpeechPhrase>? PhraseOpening;

    public static double Rms(ReadOnlySpan<short> frame)
    {
        if (frame.Length == 0) return 0;
        double sum = 0;
        foreach (short v in frame)
        {
            double s = v / 32768.0;
            sum += s * s;
        }
        return Math.Sqrt(sum / frame.Length);
    }

    public void Push(short[] frame, double rms)
    {
        double gate = Gate;
        if (!InSpeech)
        {
            // Learn the background only between phrases: slowly upwards, quickly downwards.
            if (_noiseFloor <= 0) _noiseFloor = rms;
            else _noiseFloor += (rms - _noiseFloor) * (rms > _noiseFloor ? 0.02 : 0.15);

            _preRoll.Enqueue(frame);
            while (_preRoll.Count > PreRollFrames) _preRoll.Dequeue();

            _loudRun = rms >= gate ? _loudRun + 1 : 0;
            if (_loudRun == 0) _quietFrames++;
            if (_loudRun >= StartFrames) BeginPhrase();
            return;
        }

        _phrase.Add(frame);
        if (rms >= gate) _voicedFrames++;
        _silentFrames = rms >= gate * 0.76 ? 0 : _silentFrames + 1;

        if (OpeningMs > 0 && !_earlyRaised && _phrase.Count * FrameMs >= OpeningMs && _voicedFrames >= MinVoicedFrames)
        {
            _earlyRaised = true;
            PhraseOpening?.Invoke(Snapshot());
        }

        if (_silentFrames * FrameMs >= EndSilenceMs || _phrase.Count >= MaxPhraseFrames) EndPhrase();
    }

    /// <summary>Ends the current phrase now (push-to-talk key released).</summary>
    public void Flush()
    {
        if (InSpeech) EndPhrase();
    }

    /// <summary>Forgets everything heard so far (microphone changed, laptop woke up).</summary>
    public void Reset()
    {
        bool was = InSpeech;
        InSpeech = false;
        _preRoll.Clear();
        _phrase.Clear();
        _noiseFloor = 0;
        _loudRun = _voicedFrames = _silentFrames = _quietFrames = 0;
        _earlyRaised = false;
        if (was) SpeechChanged?.Invoke(false);
    }

    private void BeginPhrase()
    {
        InSpeech = true;
        _loudRun = 0;
        _silentFrames = 0;
        _voicedFrames = StartFrames;
        _earlyRaised = false;
        _phrase.Clear();
        while (_preRoll.Count > 0) _phrase.Add(_preRoll.Dequeue());
        SpeechChanged?.Invoke(true);
    }

    private void EndPhrase()
    {
        bool isSpeech = _voicedFrames >= MinVoicedFrames;
        var phrase = isSpeech ? Snapshot() : null;
        InSpeech = false;
        _phrase.Clear();
        _voicedFrames = _silentFrames = 0;
        _quietFrames = EndSilenceMs / FrameMs;
        SpeechChanged?.Invoke(false);
        if (phrase != null) PhraseCompleted?.Invoke(phrase);
    }

    private SpeechPhrase Snapshot()
    {
        int total = 0;
        foreach (var f in _phrase) total += f.Length;
        var merged = new short[total];
        int at = 0;
        foreach (var f in _phrase)
        {
            Array.Copy(f, 0, merged, at, f.Length);
            at += f.Length;
        }
        return new SpeechPhrase(merged, _voicedFrames * FrameMs, _quietFrames * FrameMs, Gate);
    }
}
