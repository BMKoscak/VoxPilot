using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using VoxPilot.Models;

namespace VoxPilot.Services;

public enum TalkbackRoute { None, Kokoro, WindowsVoice, Online }

/// <summary>
/// Speaks replies and plays the short state sounds. English uses the offline Kokoro voices, other languages a voice
/// installed in Windows. Text only goes to Microsoft's online voices when the user switched them on.
/// </summary>
public sealed class TalkbackService(SpeechWorkerClient worker)
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private long _quietUntil;
    private int _playing;
    private volatile bool _kokoroWorks = true;

    /// <summary>VoxPilot itself is audible right now, so the microphone should be ignored.</summary>
    public bool IsAudible => Volatile.Read(ref _playing) > 0 || Environment.TickCount64 < Interlocked.Read(ref _quietUntil);

    /// <summary>Which voice would answer in this language.</summary>
    public TalkbackRoute RouteFor(string language, AppConfig config, bool neuralAllowed)
    {
        bool english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        if (english && neuralAllowed && _kokoroWorks) return TalkbackRoute.Kokoro;
        if (!english && config.OnlineVoices) return TalkbackRoute.Online;
        // Slovenian read by an English voice is noise; better to only show the text.
        return FindWindowsVoice(language) != null ? TalkbackRoute.WindowsVoice : TalkbackRoute.None;
    }

    public async Task SpeakAsync(string text, VoicePersona voice, string language, AppConfig config, bool neuralAllowed)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        await _oneAtATime.WaitAsync();
        try { await Task.Run(() => SpeakCoreAsync(text, voice, language, config, neuralAllowed)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { RecognitionLog.Write($"talkback failed: {ex.Message}"); }
        finally { _oneAtATime.Release(); }
    }

    private async Task SpeakCoreAsync(string text, VoicePersona voice, string language, AppConfig config, bool neuralAllowed)
    {
        if (voice.UseCustomClip && File.Exists(voice.CustomClipPath))
        {
            Play(await File.ReadAllBytesAsync(voice.CustomClipPath));
            return;
        }

        var route = RouteFor(language, config, neuralAllowed);
        if (route == TalkbackRoute.Online)
        {
            try
            {
                bool male = voice.KokoroVoiceId.Length > 1 && voice.KokoroVoiceId[1] == 'm';
                string mp3 = await worker.SpeakOnlineAsync(text, language, male, voice.Speed);
                await PlayMp3Async(mp3, voice.Volume / 100.0);
                try { Directory.Delete(Path.GetDirectoryName(mp3)!, true); } catch (IOException) { }
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                // No internet: fall back to a voice on this PC.
                route = FindWindowsVoice(language) != null ? TalkbackRoute.WindowsVoice : TalkbackRoute.None;
            }
        }

        if (route == TalkbackRoute.Kokoro)
        {
            try
            {
                var (samples, rate) = await worker.SpeakOfflineAsync(text, voice.KokoroVoiceId, voice.Speed);
                Play(BuildWavBytes(NeedsShaping(voice) ? ApplyVoiceDsp(samples, rate, voice) : samples, rate));
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                // Not downloaded yet and offline: use a Windows voice until the next start.
                _kokoroWorks = false;
                route = TalkbackRoute.WindowsVoice;
            }
        }

        if (route == TalkbackRoute.WindowsVoice && SpeakWithWindows(text, voice, language) is { } wav)
        {
            var (samples, rate) = ReadPcm16Wav(wav);
            Play(BuildWavBytes(ApplyVoiceDsp(samples, rate, voice), rate));
        }
    }

    private static bool NeedsShaping(VoicePersona v) =>
        Math.Abs(v.PitchSemitones) > 0.05 || Math.Abs(v.BassDb) > 0.1 || Math.Abs(v.TrebleDb) > 0.1 || v.RoboticMix > 0.02 || v.Volume < 98;

    private void Play(byte[] wav)
    {
        Interlocked.Increment(ref _playing);
        try
        {
            using var stream = new MemoryStream(wav);
            using var player = new SoundPlayer(stream);
            player.PlaySync();
        }
        finally
        {
            // Room echo lasts a little longer than the sound.
            Interlocked.Exchange(ref _quietUntil, Environment.TickCount64 + 250);
            Interlocked.Decrement(ref _playing);
        }
    }

    private async Task PlayMp3Async(string path, double volume)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _playing);
        try
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                var player = new System.Windows.Media.MediaPlayer { Volume = Math.Clamp(volume, 0.1, 1.0) };
                player.MediaEnded += (_, _) => { player.Close(); done.TrySetResult(); };
                player.MediaFailed += (_, _) => { player.Close(); done.TrySetResult(); };
                player.Open(new Uri(path, UriKind.Absolute));
                player.Play();
            });
            await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(60)));
        }
        finally
        {
            Interlocked.Exchange(ref _quietUntil, Environment.TickCount64 + 250);
            Interlocked.Decrement(ref _playing);
        }
    }

    /// <summary>Two soft notes: rising when VoxPilot wakes, falling when it goes back to sleep.</summary>
    public void PlayChime(bool waking) => Task.Run(() =>
    {
        const int rate = 24000;
        var pcm = new short[(int)(rate * 0.19)];
        double first = waking ? 523.25 : 659.25, second = waking ? 783.99 : 440.0;
        int half = pcm.Length / 2;
        for (int i = 0; i < pcm.Length; i++)
        {
            double local = i % half / (double)half;
            double envelope = Math.Sin(Math.PI * local) * Math.Exp(-local * 2.4);
            pcm[i] = (short)(Math.Sin(2 * Math.PI * (i < half ? first : second) * i / rate) * 0.16 * envelope * short.MaxValue);
        }
        try { Play(BuildWavBytes(pcm, rate)); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { }
    });

    #region Voices installed in Windows (classic and modern)

    private static readonly string[] VoiceCategories =
    [
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices",
        // Voices added with a language pack, such as Slovenian "Lado", are only listed here.
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices",
    ];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> VoiceCache = new();

    /// <summary>Id of an installed voice for the language, or null.</summary>
    public static string? FindWindowsVoice(string language) =>
        VoiceCache.GetOrAdd(language.Split('-')[0].ToLowerInvariant(), static lang =>
        {
            try
            {
                foreach (var (id, lcids) in EnumerateVoices())
                    foreach (int lcid in lcids)
                        if (CultureInfo.GetCultureInfo(lcid).TwoLetterISOLanguageName == lang) return id;
            }
            catch (Exception ex) when (ex is COMException or CultureNotFoundException or InvalidCastException) { }
            return null;
        });

    /// <summary>Looks again after the user installed a language pack.</summary>
    public static void ForgetVoices() => VoiceCache.Clear();

    private static IEnumerable<(string Id, int[] Lcids)> EnumerateVoices()
    {
        var categoryType = Type.GetTypeFromProgID("SAPI.SpObjectTokenCategory");
        if (categoryType == null) yield break;
        foreach (string path in VoiceCategories)
        {
            dynamic category = Activator.CreateInstance(categoryType)!;
            dynamic tokens;
            try { category.SetId(path, false); tokens = category.EnumerateTokens("", ""); }
            catch (COMException) { continue; }
            int count = (int)tokens.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic token = tokens.Item(i);
                string languages;
                try { languages = (string)token.GetAttribute("Language"); }
                catch (COMException) { continue; }
                var lcids = languages.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(h => int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? v : 0)
                    .Where(v => v > 0).ToArray();
                yield return ((string)token.Id, lcids);
            }
        }
    }

    private static byte[]? SpeakWithWindows(string text, VoicePersona voice, string language)
    {
        string? id = FindWindowsVoice(language);
        var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
        var tokenType = Type.GetTypeFromProgID("SAPI.SpObjectToken");
        var streamType = Type.GetTypeFromProgID("SAPI.SpFileStream");
        if (id == null || voiceType == null || tokenType == null || streamType == null) return null;

        string wav = Path.Combine(Path.GetTempPath(), $"voxpilot_{Guid.NewGuid():N}.wav");
        try
        {
            dynamic speaker = Activator.CreateInstance(voiceType)!;
            dynamic token = Activator.CreateInstance(tokenType)!;
            token.SetId(id);
            speaker.Voice = token;
            // Pitch shifting also changes the tempo, so ask for the opposite here.
            double pitch = Math.Pow(2.0, voice.PitchSemitones / 12.0);
            speaker.Rate = (int)Math.Clamp(Math.Round((voice.Speed / pitch - 1.0) * 9.0), -10, 10);
            dynamic stream = Activator.CreateInstance(streamType)!;
            stream.Open(wav, 3 /* SSFMCreateForWrite */, false);
            speaker.AudioOutputStream = stream;
            speaker.Speak(text, 0);
            stream.Close();
            return File.ReadAllBytes(wav);
        }
        catch (COMException) { return null; }
        finally { try { File.Delete(wav); } catch (IOException) { } }
    }

    #endregion

    #region Sound shaping and WAV

    private static short[] ApplyVoiceDsp(short[] input, int sampleRate, VoicePersona p)
    {
        double pitchRatio = Math.Pow(2.0, p.PitchSemitones / 12.0);
        int outLen = Math.Max(1, (int)(input.Length / pitchRatio));
        var buf = new double[outLen];

        // 1. Pitch-shift resampling
        for (int i = 0; i < outLen; i++)
        {
            double src = i * pitchRatio;
            int i0 = (int)src;
            int i1 = Math.Min(input.Length - 1, i0 + 1);
            double frac = src - i0;
            buf[i] = ((input[i0] * (1.0 - frac)) + (input[i1] * frac)) / 32768.0;
        }

        // 2. Simple Low/High EQ shaping + Cybernetic Ring Modulator + Volume
        double bassGain = Math.Pow(10.0, p.BassDb / 20.0) - 1.0;
        double trebleGain = Math.Pow(10.0, p.TrebleDb / 20.0) - 1.0;
        double lpState = 0;
        double alpha = 2.0 * Math.PI * 220.0 / sampleRate;
        alpha = Math.Clamp(alpha, 0.01, 0.45);

        double volScale = Math.Clamp(p.Volume / 100.0, 0.1, 1.4);
        var output = new short[outLen];

        for (int i = 0; i < outLen; i++)
        {
            double x = buf[i];
            lpState += alpha * (x - lpState);
            double hp = x - lpState;
            double y = x + (lpState * bassGain * 0.55) + (hp * trebleGain * 0.45);

            if (p.RoboticMix > 0.02)
            {
                double mod = Math.Sin(2.0 * Math.PI * 62.0 * i / sampleRate);
                y = (y * (1.0 - p.RoboticMix * 0.65)) + (y * mod * p.RoboticMix);
            }

            y *= volScale;
            output[i] = (short)Math.Clamp(y * 32767.0, short.MinValue, short.MaxValue);
        }

        return output;
    }

    private static (short[] samples, int sampleRate) ReadPcm16Wav(byte[] wav)
    {
        if (wav.Length < 44) return (Array.Empty<short>(), 16000);
        int pos = 12;
        int channels = 1;
        int sr = 22050;
        int bits = 16;
        int dataStart = 44;
        int dataLen = wav.Length - 44;

        while (pos + 8 <= wav.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
            int sz = BitConverter.ToInt32(wav, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(wav, pos + 10);
                sr = BitConverter.ToInt32(wav, pos + 12);
                bits = BitConverter.ToInt16(wav, pos + 22);
            }
            else if (id == "data")
            {
                dataStart = pos + 8;
                dataLen = Math.Min(sz, wav.Length - dataStart);
                break;
            }
            pos += 8 + sz + (sz % 2);
        }

        int bytesPerSample = Math.Max(1, bits / 8);
        int frames = dataLen / (bytesPerSample * Math.Max(1, channels));
        var mono = new short[frames];
        for (int i = 0; i < frames; i++)
        {
            int off = dataStart + i * bytesPerSample * channels;
            if (bits == 16 && off + 1 < wav.Length)
                mono[i] = BitConverter.ToInt16(wav, off);
            else if (bits == 8 && off < wav.Length)
                mono[i] = (short)((wav[off] - 128) * 256);
        }
        return (mono, sr);
    }

    public static byte[] BuildWavBytes(short[] pcm16, int sampleRate)
    {
        int dataBytes = pcm16.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        byte[] raw = new byte[dataBytes];
        Buffer.BlockCopy(pcm16, 0, raw, 0, dataBytes);
        bw.Write(raw);
        return ms.ToArray();
    }

    #endregion
}
