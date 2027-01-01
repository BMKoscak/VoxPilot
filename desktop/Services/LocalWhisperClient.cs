using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxPilot.Services;

public class WhisperTranscribeResult
{
    public string Text { get; set; } = "";
    public string DetectedLanguage { get; set; } = "en";
    public int LatencyMs { get; set; }
    public string Engine { get; set; } = "whisper-tiny";
    public bool Skipped { get; set; }
    /// <summary>Transcript before noise rejection / hallucination cleanup.</summary>
    public string RawText { get; set; } = "";
    /// <summary>True when the worker judged the clip to be noise rather than speech.</summary>
    public bool Rejected { get; set; }
    public double? NoSpeechProb { get; set; }
    public double? AvgLogprob { get; set; }
    public double DurationSec { get; set; }
}

public class CandidateScores
{
    public string Transcript { get; set; } = "";
    public double TranscriptScore { get; set; }
    public System.Collections.Generic.List<(string Text, string Lang, double Score)> Ranked { get; } = new();
    public int Ms { get; set; }
}

/// <summary>
/// Manages the silent headless local ONNX Whisper worker over stdin/stdout pipes
/// (and WinBridge.exe offline SAPI fallback when "windows-sapi" is selected).
/// Zero HTTP ports, zero web browser.
/// </summary>
public class LocalWhisperClient : IDisposable
{
    private readonly string _projectRoot;
    private Process? _workerProc;
    private int _reqSeq;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private bool _disposed;

    public event Action<string, int>? OnModelStatus;

    public LocalWhisperClient(string projectRoot)
    {
        _projectRoot = projectRoot;
    }

    public async Task StartAsync(string initialModelId = "whisper-tiny", bool ecoMode = true, string initialVoiceId = "af_heart")
    {
        EnsureProcessStarted();
        if (initialModelId != "windows-sapi")
        {
            _ = LoadModelAsync(initialModelId, ecoMode, initialVoiceId);
        }
        else
        {
            _ = SendRequestAsync(new { cmd = "load_kokoro" }, TimeSpan.FromMinutes(3));
        }
        await Task.CompletedTask;
    }

    private void EnsureProcessStarted()
    {
        if (_workerProc != null && !_workerProc.HasExited) return;

        string workerScript = Path.Combine(_projectRoot, "src", "whisper-worker.js");
        string nodeExe = ResolveNodeExecutable(_projectRoot)
            ?? throw new InvalidOperationException(
                "Node.js runtime not found. Please reinstall VoxPilot with the latest VoxPilot-Setup.exe.");
        var psi = new ProcessStartInfo
        {
            FileName = nodeExe,
            Arguments = $"\"{workerScript}\"",
            WorkingDirectory = _projectRoot,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };

        _workerProc = Process.Start(psi);
        if (_workerProc == null) throw new InvalidOperationException("Could not start local Node ONNX Whisper worker.");

        var proc = _workerProc;
        Task.Run(() => ReadStdoutLoopAsync(proc));
        // stderr must be drained: ONNX Runtime / Node warnings otherwise fill the pipe buffer and the worker
        // blocks mid-transcription (looks like "VoxPilot takes forever to respond").
        Task.Run(async () =>
        {
            try
            {
                while (await proc.StandardError.ReadLineAsync() is string line)
                {
                    if (line.Length > 0) LastWorkerError = line.Length > 300 ? line[..300] : line;
                }
            }
            catch { }
        });
    }

    /// <summary>
    /// Finds node.exe: the runtime bundled by the installer first, then PATH, then the usual
    /// Node.js install folders (PATH is often stale for apps started right after installing Node).
    /// </summary>
    internal static string? ResolveNodeExecutable(string projectRoot)
    {
        string bundled = Path.Combine(projectRoot, "runtime", "node", "node.exe");
        if (File.Exists(bundled)) return bundled;

        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim().Trim('"'), "node.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }

        string[] wellKnown =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs", "node.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nvm", "nodejs", "node.exe"),
        };
        foreach (string candidate in wellKnown)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Last line the worker wrote to stderr (diagnostics only).</summary>
    public string LastWorkerError { get; private set; } = "";

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private async Task ReadStdoutLoopAsync(Process proc)
    {
        try
        {
            while (!proc.HasExited)
            {
                string? line = await proc.StandardOutput.ReadLineAsync();
                if (line == null) break;
                line = line.Trim();
                if (!line.StartsWith("{")) continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement.Clone();

                    if (root.TryGetProperty("event", out var evProp))
                    {
                        string evName = evProp.GetString() ?? "";
                        if (evName == "model_status")
                        {
                            string detail = root.TryGetProperty("detail", out var dp) ? (dp.GetString() ?? "") :
                                            root.TryGetProperty("status", out var sp) ? (sp.GetString() ?? "") : "";
                            int pct = root.TryGetProperty("progress", out var pp) && pp.TryGetInt32(out int pVal) ? pVal : 0;
                            OnModelStatus?.Invoke(detail, pct);
                        }
                        continue;
                    }

                    if (root.TryGetProperty("id", out var idProp))
                    {
                        string id = idProp.GetString() ?? "";
                        if (_pending.TryRemove(id, out var tcs))
                        {
                            tcs.TrySetResult(root);
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            foreach (var kv in _pending)
            {
                kv.Value.TrySetCanceled();
            }
            _pending.Clear();
        }
    }

    public async Task LoadModelAsync(string modelId, bool ecoMode, string voiceId = "af_heart")
    {
        if (modelId == "windows-sapi")
        {
            OnModelStatus?.Invoke("Windows Offline SAPI Ready", 100);
            return;
        }

        EnsureProcessStarted();
        await SendRequestAsync(new
        {
            cmd = "load_model",
            modelId,
            ecoMode,
            voiceId,
            warmupKokoro = false
        }, TimeSpan.FromMinutes(3));
    }

    public async Task<WhisperTranscribeResult> TranscribePcm16kAsync(
        byte[] pcm16Bytes,
        string modelId,
        string language,
        bool translateToEnglish,
        bool ecoMode,
        System.Collections.Generic.IReadOnlyList<string>? autoLanguages = null,
        string fallbackLanguage = "en")
    {
        if (modelId == "windows-sapi")
        {
            return await TranscribeViaWinBridgeSapiAsync(pcm16Bytes);
        }

        EnsureProcessStarted();
        var res = await SendRequestAsync(new
        {
            cmd = "transcribe_b64",
            pcmBase64 = Convert.ToBase64String(pcm16Bytes),
            modelId,
            language,
            translateToEnglish,
            ecoMode,
            autoLanguages = autoLanguages ?? Array.Empty<string>(),
            fallbackLanguage
        }, TimeSpan.FromSeconds(60));

        if (res.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.False)
        {
            string err = res.TryGetProperty("error", out var ep) ? (ep.GetString() ?? "") : "unknown error";
            throw new InvalidOperationException($"Speech model error: {err}");
        }

        return new WhisperTranscribeResult
        {
            Text = res.TryGetProperty("text", out var tp) ? (tp.GetString() ?? "").Trim() : "",
            DetectedLanguage = res.TryGetProperty("detectedLanguage", out var dl) ? (dl.GetString() ?? "en") : "en",
            LatencyMs = res.TryGetProperty("latencyMs", out var lp) && lp.TryGetInt32(out int ms) ? ms : 0,
            Engine = modelId,
            Skipped = res.TryGetProperty("skipped", out var sk) && sk.ValueKind == JsonValueKind.True,
            RawText = res.TryGetProperty("rawText", out var rt) && rt.ValueKind == JsonValueKind.String ? (rt.GetString() ?? "") : "",
            Rejected = res.TryGetProperty("rejected", out var rj) && rj.ValueKind == JsonValueKind.True,
            NoSpeechProb = res.TryGetProperty("noSpeechProb", out var ns) && ns.ValueKind == JsonValueKind.Number ? ns.GetDouble() : null,
            AvgLogprob = res.TryGetProperty("avgLogprob", out var al) && al.ValueKind == JsonValueKind.Number ? al.GetDouble() : null,
            DurationSec = res.TryGetProperty("durationSec", out var du) && du.ValueKind == JsonValueKind.Number ? du.GetDouble() : 0
        };
    }

    /// <summary>
    /// Asks the worker how well each phrase fits the audio of the last transcribed clip
    /// (average log-probability; the free transcript is scored the same way for reference).
    /// </summary>
    public async Task<CandidateScores?> ScoreCandidatesAsync(System.Collections.Generic.IReadOnlyList<(string Text, string Lang)> phrases)
    {
        if (phrases.Count == 0 || _workerProc == null || _workerProc.HasExited) return null;
        var payload = new System.Collections.Generic.List<object>();
        foreach (var (text, lang) in phrases) payload.Add(new { text, lang });
        var res = await SendRequestAsync(new { cmd = "score_candidates", phrases = payload, top = 5 }, TimeSpan.FromSeconds(20));
        if (!res.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) return null;

        var result = new CandidateScores
        {
            Transcript = res.TryGetProperty("transcript", out var t) ? (t.GetString() ?? "") : "",
            TranscriptScore = res.TryGetProperty("transcriptScore", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetDouble() : double.NegativeInfinity,
            Ms = res.TryGetProperty("ms", out var ms) && ms.TryGetInt32(out int m) ? m : 0
        };
        if (res.TryGetProperty("scores", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in arr.EnumerateArray())
            {
                result.Ranked.Add((
                    e.TryGetProperty("text", out var et) ? (et.GetString() ?? "") : "",
                    e.TryGetProperty("lang", out var el) ? (el.GetString() ?? "") : "",
                    e.TryGetProperty("score", out var es) && es.ValueKind == JsonValueKind.Number ? es.GetDouble() : double.NegativeInfinity));
            }
        }
        return result;
    }

    public async Task<(short[]? pcmSamples, int sampleRate, string? mp3FilePath)> SynthesizeHumanVoiceAsync(
        string text,
        string langCode = "en",
        string voiceId = "af_heart",
        double speed = 1.03)
    {
        EnsureProcessStarted();
        var res = await SendRequestAsync(new
        {
            cmd = "human_tts",
            text,
            language = string.IsNullOrWhiteSpace(langCode) ? "en" : langCode,
            voiceId = string.IsNullOrWhiteSpace(voiceId) ? "af_heart" : voiceId,
            speed
        }, TimeSpan.FromSeconds(45));

        if (res.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True)
        {
            if (res.TryGetProperty("kind", out var kindProp) && kindProp.GetString() == "mp3_file" &&
                res.TryGetProperty("mp3Path", out var mp3Prop))
            {
                return (null, 24000, mp3Prop.GetString());
            }

            if (res.TryGetProperty("pcmBase64", out var b64Prop))
            {
                byte[] raw = Convert.FromBase64String(b64Prop.GetString() ?? "");
                short[] samples = new short[raw.Length / 2];
                Buffer.BlockCopy(raw, 0, samples, 0, samples.Length * 2);
                int sr = res.TryGetProperty("sampleRate", out var srp) && srp.TryGetInt32(out int v) ? v : 24000;
                return (samples, sr, null);
            }
        }
        return (null, 24000, null);
    }

    private async Task<WhisperTranscribeResult> TranscribeViaWinBridgeSapiAsync(byte[] pcm16Bytes)
    {
        var sw = Stopwatch.StartNew();
        string bridgeExe = Path.Combine(_projectRoot, "bin", "WinBridge.exe");
        if (!File.Exists(bridgeExe)) return new WhisperTranscribeResult { Skipped = true };

        short[] samples = new short[pcm16Bytes.Length / 2];
        Buffer.BlockCopy(pcm16Bytes, 0, samples, 0, samples.Length * 2);
        string wavFile = Path.Combine(Path.GetTempPath(), $"voxpilot_sapi_{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(wavFile, AudioCaptureAndDspService.BuildWavBytes(samples, 16000));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bridgeExe,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return new WhisperTranscribeResult { Skipped = true };

            await p.StandardOutput.ReadLineAsync(); // ready event
            string req = JsonSerializer.Serialize(new { id = "1", cmd = "recognize_wav", wavPath = wavFile });
            await p.StandardInput.WriteLineAsync(req);
            await p.StandardInput.FlushAsync();

            while (!p.HasExited)
            {
                var line = await p.StandardOutput.ReadLineAsync();
                if (line == null) break;
                if (line.Contains("\"id\":\"1\""))
                {
                    try { p.Kill(); } catch { }
                    using var doc = JsonDocument.Parse(line);
                    string txt = doc.RootElement.TryGetProperty("text", out var t) ? (t.GetString() ?? "") : "";
                    return new WhisperTranscribeResult
                    {
                        Text = txt.Trim(),
                        Engine = "windows-sapi",
                        LatencyMs = (int)sw.ElapsedMilliseconds
                    };
                }
            }
        }
        finally
        {
            try { File.Delete(wavFile); } catch { }
        }

        return new WhisperTranscribeResult { Skipped = true };
    }

    private async Task<JsonElement> SendRequestAsync(object payloadObj, TimeSpan timeout)
    {
        if (_workerProc == null || _workerProc.HasExited) EnsureProcessStarted();

        string id = Interlocked.Increment(ref _reqSeq).ToString();
        var dict = JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, object?>>(
            JsonSerializer.Serialize(payloadObj))!;
        dict["id"] = id;

        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        string jsonLine = JsonSerializer.Serialize(dict);
        // Transcription and talkback requests come from different threads; interleaved writes corrupt the JSON lines.
        await _writeLock.WaitAsync();
        try
        {
            await _workerProc!.StandardInput.WriteLineAsync(jsonLine);
            await _workerProc.StandardInput.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }

        using var cts = new CancellationTokenSource(timeout);
        await using var reg = cts.Token.Register(() =>
        {
            if (_pending.TryRemove(id, out var pendingTcs))
                pendingTcs.TrySetException(new TimeoutException("Local speech worker timed out."));
        });

        return await tcs.Task;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_workerProc != null && !_workerProc.HasExited)
                _workerProc.Kill(true);
        }
        catch { }
    }
}
