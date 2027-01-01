using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using VoxPilot.Models;

namespace VoxPilot.Services;

/// <summary>
/// Zero-dependency native Windows 16kHz microphone capture (winmm.dll) with pre-roll VAD,
/// 3-second custom voice clip recorder, SAPI5 COM speech synthesis, and real-time C# DSP voice shaper.
/// </summary>
public class AudioCaptureAndDspService : IDisposable
{
    #region winmm.dll P/Invoke

    private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out IntPtr lphwi, uint uDeviceID, ref WAVEFORMATEX lpFormat, WaveInProc dwCallback, IntPtr dwInstance, uint dwFlags);

    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr lpWaveInHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr lpWaveInHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr hwi, IntPtr lpWaveInHdr, int uSize);

    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int waveInGetDevCaps(IntPtr uDeviceID, out WAVEINCAPS pwic, uint cbwic);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEINCAPS
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    private const uint WAVE_MAPPER = unchecked((uint)-1);
    private const uint CALLBACK_FUNCTION = 0x00030000;
    private const uint WIM_DATA = 0x3C0;

    #endregion

    public const int SampleRate = 16000;
    private const int BufferMs = 50;
    private const int SamplesPerBuffer = (SampleRate * BufferMs) / 1000; // 800 samples = 1600 bytes
    private const int BytesPerBuffer = SamplesPerBuffer * 2;
    private const int BufferCount = 8;

    private IntPtr _waveInHandle = IntPtr.Zero;
    private WaveInProc? _callbackDelegate;
    private readonly List<IntPtr> _headerPtrs = new();
    private readonly List<IntPtr> _dataPtrs = new();
    private volatile bool _capturing;
    private volatile bool _playingTalkback;
    private long _talkbackGuardUntilTick;

    // VAD & pre-roll buffers
    private readonly Queue<short[]> _preRoll = new();
    private readonly List<short[]> _speechFrames = new();
    private bool _inSpeech;
    private long _lastVoiceTick;
    private double _noiseFloor;
    private int _loudFrames;
    private int _voicedFrames;

    // Optional 3-second custom voice clip recording
    private volatile bool _recordingCustomClip;
    private readonly List<short[]> _customClipFrames = new();

    public double VadThreshold { get; set; } = 0.015;
    public int SilenceHoldMs { get; set; } = 680;
    public int SelectedDeviceId { get; set; } = -1; // -1 = WAVE_MAPPER

    public event Action<double>? OnAudioLevel;
    public event Action<bool>? OnSpeechGateChanged;
    public event Action<byte[]>? OnUtteranceCaptured;

    public bool HasInputDevice()
    {
        try { return waveInGetNumDevs() > 0; }
        catch { return false; }
    }

    public List<(int Id, string Name)> GetInputMicrophones()
    {
        var list = new List<(int, string)> { (-1, "System Default Microphone") };
        try
        {
            uint count = waveInGetNumDevs();
            for (int i = 0; i < count; i++)
            {
                if (waveInGetDevCaps((IntPtr)i, out WAVEINCAPS caps, (uint)Marshal.SizeOf<WAVEINCAPS>()) == 0)
                {
                    string name = string.IsNullOrWhiteSpace(caps.szPname) ? $"Microphone #{i + 1}" : caps.szPname.Trim();
                    list.Add((i, name));
                }
            }
        }
        catch { }
        return list;
    }

    public void SwitchMicrophoneDevice(int deviceId)
    {
        if (SelectedDeviceId == deviceId && _capturing) return;
        bool wasCapturing = _capturing;
        if (wasCapturing) StopMicrophone();
        SelectedDeviceId = deviceId;
        if (wasCapturing) StartMicrophone();
    }

    public void StartMicrophone()
    {
        if (_capturing) return;

        var fmt = new WAVEFORMATEX
        {
            wFormatTag = 1, // PCM
            nChannels = 1,
            nSamplesPerSec = SampleRate,
            wBitsPerSample = 16,
            nBlockAlign = 2,
            nAvgBytesPerSec = SampleRate * 2,
            cbSize = 0
        };

        _callbackDelegate = OnWaveInCallback;
        uint devId = SelectedDeviceId < 0 ? WAVE_MAPPER : (uint)SelectedDeviceId;
        int rc = waveInOpen(out _waveInHandle, devId, ref fmt, _callbackDelegate, IntPtr.Zero, CALLBACK_FUNCTION);
        if (rc != 0 && devId != WAVE_MAPPER)
        {
            // Fallback to default device if saved USB mic was unplugged
            rc = waveInOpen(out _waveInHandle, WAVE_MAPPER, ref fmt, _callbackDelegate, IntPtr.Zero, CALLBACK_FUNCTION);
        }
        if (rc != 0 || _waveInHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Microphone unavailable (winmm error {rc}). Check Windows microphone permissions.");
        }

        _capturing = true;
        int hdrSize = Marshal.SizeOf<WAVEHDR>();

        for (int i = 0; i < BufferCount; i++)
        {
            IntPtr dataPtr = Marshal.AllocHGlobal(BytesPerBuffer);
            var hdr = new WAVEHDR
            {
                lpData = dataPtr,
                dwBufferLength = BytesPerBuffer
            };
            IntPtr hdrPtr = Marshal.AllocHGlobal(hdrSize);
            Marshal.StructureToPtr(hdr, hdrPtr, false);

            waveInPrepareHeader(_waveInHandle, hdrPtr, hdrSize);
            waveInAddBuffer(_waveInHandle, hdrPtr, hdrSize);

            _dataPtrs.Add(dataPtr);
            _headerPtrs.Add(hdrPtr);
        }

        waveInStart(_waveInHandle);
    }

    public void StopMicrophone()
    {
        if (!_capturing) return;
        _capturing = false;

        if (_waveInHandle != IntPtr.Zero)
        {
            try { waveInReset(_waveInHandle); } catch { }
            int hdrSize = Marshal.SizeOf<WAVEHDR>();
            foreach (var hdrPtr in _headerPtrs)
            {
                try { waveInUnprepareHeader(_waveInHandle, hdrPtr, hdrSize); } catch { }
                Marshal.FreeHGlobal(hdrPtr);
            }
            foreach (var dataPtr in _dataPtrs)
            {
                Marshal.FreeHGlobal(dataPtr);
            }
            _headerPtrs.Clear();
            _dataPtrs.Clear();

            try { waveInClose(_waveInHandle); } catch { }
            _waveInHandle = IntPtr.Zero;
        }

        _inSpeech = false;
        _speechFrames.Clear();
        _preRoll.Clear();
        OnAudioLevel?.Invoke(0);
    }

    private void OnWaveInCallback(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
    {
        if (uMsg != WIM_DATA || !_capturing) return;

        try
        {
            var hdr = Marshal.PtrToStructure<WAVEHDR>(dwParam1);
            int sampleCount = (int)(hdr.dwBytesRecorded / 2);
            if (sampleCount > 0)
            {
                var frame = new short[sampleCount];
                Marshal.Copy(hdr.lpData, frame, 0, sampleCount);
                ProcessPcmFrame(frame);
            }

            if (_capturing && _waveInHandle != IntPtr.Zero)
            {
                waveInAddBuffer(_waveInHandle, dwParam1, Marshal.SizeOf<WAVEHDR>());
            }
        }
        catch { }
    }

    private void ProcessPcmFrame(short[] frame)
    {
        double sumSq = 0;
        for (int i = 0; i < frame.Length; i++)
        {
            double s = frame[i] / 32768.0;
            sumSq += s * s;
        }
        double rms = Math.Sqrt(sumSq / Math.Max(1, frame.Length));
        OnAudioLevel?.Invoke(rms);

        if (_recordingCustomClip)
        {
            lock (_customClipFrames) { _customClipFrames.Add(frame); }
            return;
        }

        long now = Environment.TickCount64;
        if (_playingTalkback || now < _talkbackGuardUntilTick)
        {
            return;
        }

        // Adaptive gate: the sensitivity slider is the floor; with a fan, traffic or music the gate rises well above
        // the measured noise so background sound neither starts a phrase nor keeps one from ending.
        double gate = Math.Max(0.004, VadThreshold);
        if (_noiseFloor > 0)
        {
            gate = Math.Max(gate, _noiseFloor * 3.0);
        }

        if (!_inSpeech)
        {
            // Track background level only between phrases; rise slowly, fall fast.
            if (_noiseFloor <= 0) _noiseFloor = rms;
            else _noiseFloor += (rms - _noiseFloor) * (rms > _noiseFloor ? 0.02 : 0.15);

            _preRoll.Enqueue(frame);
            while (_preRoll.Count > 6) _preRoll.Dequeue(); // 300ms pre-roll

            // Two loud frames in a row (~100 ms) to start: a single keyboard click or desk knock no longer
            // sends a junk clip to Whisper (each one blocked the next real command).
            _loudFrames = rms >= gate ? _loudFrames + 1 : 0;
            if (_loudFrames >= 2)
            {
                _loudFrames = 0;
                _inSpeech = true;
                _lastVoiceTick = now;
                _voicedFrames = 2;
                _speechFrames.Clear();
                while (_preRoll.Count > 0) _speechFrames.Add(_preRoll.Dequeue());
                OnSpeechGateChanged?.Invoke(true);
            }
        }
        else
        {
            _speechFrames.Add(frame);
            if (rms >= gate * 0.76)
            {
                _lastVoiceTick = now;
            }
            if (rms >= gate) _voicedFrames++;

            long silenceMs = now - _lastVoiceTick;
            bool hitMaxDuration = _speechFrames.Count >= 300; // 15s max phrase

            if (silenceMs >= SilenceHoldMs || hitMaxDuration)
            {
                _inSpeech = false;
                OnSpeechGateChanged?.Invoke(false);

                int totalSamples = 0;
                foreach (var f in _speechFrames) totalSamples += f.Length;

                // >= 250 ms in total and >= 200 ms actually above the gate: a knock, click or cough burst followed by
                // half a second of room noise is not a command and only blocks the recognizer.
                int voiced = _voicedFrames;
                _voicedFrames = 0;
                if (totalSamples >= SampleRate / 4 && voiced >= 4)
                {
                    byte[] pcmBytes = new byte[totalSamples * 2];
                    int offset = 0;
                    foreach (var f in _speechFrames)
                    {
                        Buffer.BlockCopy(f, 0, pcmBytes, offset, f.Length * 2);
                        offset += f.Length * 2;
                    }
                    _speechFrames.Clear();
                    Task.Run(() => OnUtteranceCaptured?.Invoke(pcmBytes));
                }
                else
                {
                    _speechFrames.Clear();
                }
            }
        }
    }

    public async Task<string> RecordThreeSecondClipAsync(string outputWavPath)
    {
        bool wasCapturing = _capturing;
        if (!wasCapturing) StartMicrophone();

        lock (_customClipFrames) { _customClipFrames.Clear(); }
        _recordingCustomClip = true;
        await Task.Delay(3000);
        _recordingCustomClip = false;

        List<short[]> captured;
        lock (_customClipFrames)
        {
            captured = new List<short[]>(_customClipFrames);
            _customClipFrames.Clear();
        }

        if (!wasCapturing) StopMicrophone();

        int totalSamples = 0;
        foreach (var f in captured) totalSamples += f.Length;
        var merged = new short[totalSamples];
        int pos = 0;
        foreach (var f in captured)
        {
            Array.Copy(f, 0, merged, pos, f.Length);
            pos += f.Length;
        }

        var dir = Path.GetDirectoryName(outputWavPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputWavPath, BuildWavBytes(merged, SampleRate));
        return outputWavPath;
    }

    #region Installed SAPI5 Voices + Real-Time C# DSP Talkback Synthesizer

    public List<string> GetInstalledWindowsVoices()
    {
        var names = new List<string>();
        try
        {
            Type? spType = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (spType == null) return names;
            dynamic spVoice = Activator.CreateInstance(spType)!;
            dynamic voices = spVoice.GetVoices();
            int count = (int)voices.Count;
            for (int i = 0; i < count; i++)
            {
                string desc = voices.Item(i).GetDescription();
                if (!string.IsNullOrWhiteSpace(desc)) names.Add(desc);
            }
        }
        catch { }
        return names;
    }

    public async Task SpeakTalkbackAsync(string text, VoicePersona persona, LocalWhisperClient? whisperWorker = null, string langCode = "en")
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        await Task.Run(async () =>
        {
            _playingTalkback = true;
            try
            {
                // 1. Custom recorded voice clip option
                if (persona.UseCustomClip && !string.IsNullOrWhiteSpace(persona.CustomClipPath) && File.Exists(persona.CustomClipPath))
                {
                    using var clipPlayer = new SoundPlayer(persona.CustomClipPath);
                    clipPlayer.PlaySync();
                    return;
                }

                short[]? rawPcm = null;
                int sampleRate = 24000;

                // 2. Real Human Voice via Local Kokoro-82M (EN) or Multilingual Natural Neural Voice (25+ languages!)
                if ((persona.Engine == "kokoro" || persona.Engine == "neural-mms") && whisperWorker != null)
                {
                    var human = await whisperWorker.SynthesizeHumanVoiceAsync(
                        text,
                        langCode,
                        persona.KokoroVoiceId,
                        persona.Speed);

                    if (!string.IsNullOrWhiteSpace(human.mp3FilePath) && File.Exists(human.mp3FilePath))
                    {
                        await PlayMp3OnDispatcherAsync(human.mp3FilePath, persona.Volume / 100.0);
                        try { Directory.Delete(Path.GetDirectoryName(human.mp3FilePath)!, true); } catch { }
                        return;
                    }

                    if (human.pcmSamples != null && human.pcmSamples.Length > 0)
                    {
                        rawPcm = human.pcmSamples;
                        sampleRate = human.sampleRate;
                    }
                }

                // 3. Zero-RAM SAPI5 WAV synthesis into memory
                if (rawPcm == null)
                {
                    var sapiWav = SynthesizeSapiToWavFile(text, persona);
                    if (sapiWav != null && File.Exists(sapiWav))
                    {
                        try
                        {
                            (rawPcm, sampleRate) = ReadPcm16Wav(File.ReadAllBytes(sapiWav));
                        }
                        finally
                        {
                            try { File.Delete(sapiWav); } catch { }
                        }
                    }
                }

                if (rawPcm == null || rawPcm.Length == 0) return;

                // 4. Preserve pure 24kHz studio human voice unless user explicitly dialed custom pitch/EQ/modulator
                bool needsCustomDsp = Math.Abs(persona.PitchSemitones) > 0.05 ||
                                      Math.Abs(persona.BassDb) > 0.1 ||
                                      Math.Abs(persona.TrebleDb) > 0.1 ||
                                      persona.RoboticMix > 0.02 ||
                                      persona.Volume < 98;

                short[] shaped = needsCustomDsp ? ApplyVoiceDsp(rawPcm, sampleRate, persona) : rawPcm;
                byte[] finalWav = BuildWavBytes(shaped, sampleRate);

                using var ms = new MemoryStream(finalWav);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch { }
            finally
            {
                _talkbackGuardUntilTick = Environment.TickCount64 + 260;
                _playingTalkback = false;
            }
        });
    }

    private static Task PlayMp3OnDispatcherAsync(string mp3Path, double volume)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp == null)
        {
            tcs.TrySetResult(false);
            return tcs.Task;
        }

        disp.BeginInvoke(() =>
        {
            try
            {
                var mp = new System.Windows.Media.MediaPlayer();
                mp.Volume = Math.Clamp(volume, 0.1, 1.0);
                mp.MediaEnded += (_, _) => { mp.Close(); tcs.TrySetResult(true); };
                mp.MediaFailed += (_, _) => { mp.Close(); tcs.TrySetResult(false); };
                mp.Open(new Uri(mp3Path, UriKind.Absolute));
                mp.Play();
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    public void PlayStateChime(bool wakingUp)
    {
        Task.Run(() =>
        {
            _playingTalkback = true;
            try
            {
                int sr = 24000;
                int len = (int)(sr * 0.19);
                var pcm = new short[len];
                double f1 = wakingUp ? 523.25 : 659.25; // C5 -> E5/G5 or E5 -> C5
                double f2 = wakingUp ? 783.99 : 440.00;

                for (int i = 0; i < len; i++)
                {
                    double t = (double)i / sr;
                    double freq = i < len / 2 ? f1 : f2;
                    double localT = (i % (len / 2)) / (double)(len / 2);
                    double env = Math.Sin(Math.PI * localT) * Math.Exp(-localT * 2.4);
                    double sample = Math.Sin(2 * Math.PI * freq * t) * 0.22 * env;
                    pcm[i] = (short)Math.Clamp(sample * 32767, short.MinValue, short.MaxValue);
                }

                using var ms = new MemoryStream(BuildWavBytes(pcm, sr));
                using var sp = new SoundPlayer(ms);
                sp.PlaySync();
            }
            catch { }
            finally
            {
                _talkbackGuardUntilTick = Environment.TickCount64 + 180;
                _playingTalkback = false;
            }
        });
    }

    private static string? SynthesizeSapiToWavFile(string text, VoicePersona persona)
    {
        try
        {
            string tmp = Path.Combine(Path.GetTempPath(), $"voxpilot_tb_{Guid.NewGuid():N}.wav");
            Type? spVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            Type? spStreamType = Type.GetTypeFromProgID("SAPI.SpFileStream");
            if (spVoiceType == null || spStreamType == null) return null;

            dynamic voice = Activator.CreateInstance(spVoiceType)!;
            if (!string.IsNullOrWhiteSpace(persona.SystemVoiceName))
            {
                dynamic voices = voice.GetVoices();
                int cnt = (int)voices.Count;
                for (int i = 0; i < cnt; i++)
                {
                    string desc = voices.Item(i).GetDescription();
                    if (desc.Contains(persona.SystemVoiceName, StringComparison.OrdinalIgnoreCase))
                    {
                        voice.Voice = voices.Item(i);
                        break;
                    }
                }
            }

            // Compensate SAPI time-stretch rate so pitch resampling preserves natural speed
            double pitchRatio = Math.Pow(2.0, persona.PitchSemitones / 12.0);
            double compensatedSpeed = persona.Speed / pitchRatio;
            int sapiRate = (int)Math.Clamp(Math.Round((compensatedSpeed - 1.0) * 9.0), -10, 10);
            voice.Rate = sapiRate;
            voice.Volume = Math.Clamp(persona.Volume, 10, 100);

            dynamic stream = Activator.CreateInstance(spStreamType)!;
            // SSFMCreateForWrite = 3
            stream.Open(tmp, 3, false);
            voice.AudioOutputStream = stream;
            voice.Speak(text, 0);
            stream.Close();
            return tmp;
        }
        catch
        {
            return null;
        }
    }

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

    public void Dispose()
    {
        StopMicrophone();
    }
}
