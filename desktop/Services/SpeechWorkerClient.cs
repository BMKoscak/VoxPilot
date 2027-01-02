using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using VoxPilot.Core;
using VoxPilot.Models;

namespace VoxPilot.Services;

public sealed record Transcript(
    string Text,
    string Language,
    string RawText,
    bool IsNoise,
    double? NoSpeechProbability,
    double? AverageLogProbability,
    double DurationSeconds,
    int LatencyMs);

/// <param name="EndMs">Where the command after the wake phrase starts, or 0 when that is not known.</param>
public sealed record WakeResult(bool Heard, string Phrase, double Score, int EndMs, int LatencyMs);

public sealed class CandidateScores
{
    public string Transcript { get; init; } = "";
    public double TranscriptScore { get; init; } = double.NegativeInfinity;
    public List<(string Text, string Lang, double Score)> Ranked { get; } = [];
    public int Ms { get; init; }
}

public enum ModelPhase { Downloading, Loading, Ready, Failed }

public sealed record ModelStatus(string ModelId, ModelPhase Phase, int Percent, string Detail);

/// <summary>
/// Talks to the speech worker, a hidden Node.js process that runs the models. Requests and answers are JSON lines
/// over stdin/stdout, so no network port is opened. A worker that crashed or hangs is restarted on the next request.
/// </summary>
public sealed class SpeechWorkerClient : IDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _startLock = new();
    private Process? _process;
    private int _sequence;
    private volatile bool _disposed;

    public event Action<ModelStatus>? ModelStatusChanged;

    /// <summary>Last line the worker wrote to stderr (diagnostics only).</summary>
    public string LastError { get; private set; } = "";

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>For screenshots, which run without the worker.</summary>
    internal long SampleMemoryMb { get; set; }

    /// <summary>Memory used by the worker, for Settings.</summary>
    public long MemoryMb
    {
        get
        {
            if (SampleMemoryMb > 0) return SampleMemoryMb;
            try
            {
                var p = _process;
                if (p == null || p.HasExited) return 0;
                p.Refresh();
                return p.WorkingSet64 / (1024 * 1024);
            }
            catch (InvalidOperationException) { return 0; }
        }
    }

    public Task LoadModelAsync(string modelId, int threads) =>
        SendAsync(new { cmd = "load_model", modelId, threads }, TimeSpan.FromMinutes(60));

    /// <summary>Gives the memory of the recognition model back. Listening for the wake phrase goes on.</summary>
    public async Task UnloadModelAsync()
    {
        if (IsRunning) await SendAsync(new { cmd = "unload_model" }, TimeSpan.FromSeconds(20));
    }

    /// <param name="strict">The clip is the beginning of longer talk, where being surer matters more.</param>
    public async Task<WakeResult> CheckWakeAsync(short[] pcm, IReadOnlyList<(string Text, string Lang)> phrases, bool strict, int threads)
    {
        var r = await SendAsync(new
        {
            cmd = "wake_check",
            pcmBase64 = ToBase64(pcm),
            phrases = phrases.Select(p => new { text = p.Text, lang = p.Lang }),
            strict,
            threads,
        }, TimeSpan.FromMinutes(10));
        return new WakeResult(Flag(r, "heard"), Str(r, "phrase"), Num(r, "score") ?? 0, (int)(Num(r, "endMs") ?? 0), (int)(Num(r, "latencyMs") ?? 0));
    }

    public async Task<Transcript> TranscribeAsync(short[] pcm, AppConfig config, int threads)
    {
        var r = await SendAsync(new
        {
            cmd = "transcribe",
            pcmBase64 = ToBase64(pcm),
            modelId = config.ModelId,
            language = config.Language,
            translateToEnglish = config.TranslateToEnglish,
            autoLanguages = config.EffectiveAutoLanguages,
            fallbackLanguage = config.ReplyLanguage,
            threads,
        }, TimeSpan.FromMinutes(10));

        string text = Str(r, "text").Trim();
        string language = Str(r, "detectedLanguage");
        if (language.Length == 0) language = SpeechText.GuessEnglishOrSlovenian(text) ?? config.ReplyLanguage;
        return new Transcript(text, language, Str(r, "rawText"), Flag(r, "rejected") || Flag(r, "skipped"),
            Num(r, "noSpeechProb"), Num(r, "avgLogprob"), Num(r, "durationSec") ?? 0, (int)(Num(r, "latencyMs") ?? 0));
    }

    /// <summary>
    /// How well each phrase fits the audio of the last clip (average log-probability; the free transcript is scored
    /// the same way for reference). Null when the active model cannot do this.
    /// </summary>
    public async Task<CandidateScores?> ScoreCandidatesAsync(IReadOnlyList<(string Text, string Lang)> phrases)
    {
        if (phrases.Count == 0 || !IsRunning) return null;
        var r = await SendAsync(new { cmd = "score_candidates", phrases = phrases.Select(p => new { text = p.Text, lang = p.Lang }), top = 5 },
            TimeSpan.FromSeconds(20), throwOnError: false);
        if (!Flag(r, "ok")) return null;

        var result = new CandidateScores
        {
            Transcript = Str(r, "transcript"),
            TranscriptScore = Num(r, "transcriptScore") ?? double.NegativeInfinity,
            Ms = (int)(Num(r, "ms") ?? 0),
        };
        if (r.TryGetProperty("scores", out var scores) && scores.ValueKind == JsonValueKind.Array)
            foreach (var e in scores.EnumerateArray())
                result.Ranked.Add((Str(e, "text"), Str(e, "lang"), Num(e, "score") ?? double.NegativeInfinity));
        return result;
    }

    /// <summary>English speech from the offline Kokoro voices.</summary>
    public async Task<(short[] Samples, int SampleRate)> SpeakOfflineAsync(string text, string voiceId, double speed)
    {
        var r = await SendAsync(new { cmd = "tts", text, voiceId, speed }, TimeSpan.FromMinutes(5));
        byte[] raw = Convert.FromBase64String(Str(r, "pcmBase64"));
        var samples = new short[raw.Length / 2];
        Buffer.BlockCopy(raw, 0, samples, 0, samples.Length * 2);
        return (samples, (int)(Num(r, "sampleRate") ?? 24000));
    }

    /// <summary>Speech from Microsoft's online voices. Only called when the user switched them on.</summary>
    public async Task<string> SpeakOnlineAsync(string text, string language, bool male, double speed)
    {
        string folder = Path.Combine(Path.GetTempPath(), "VoxPilot", Guid.NewGuid().ToString("N"));
        var r = await SendAsync(new { cmd = "tts_online", text, language, male, speed, folder }, TimeSpan.FromSeconds(20));
        return Str(r, "mp3Path");
    }

    private async Task<JsonElement> SendAsync(object payload, TimeSpan timeout, bool throwOnError = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var process = EnsureStarted();
        string id = Interlocked.Increment(ref _sequence).ToString();
        var message = JsonSerializer.SerializeToNode(payload)!.AsObject();
        message["id"] = id;

        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            // Requests come from several threads; interleaved writes would corrupt the JSON lines.
            await _writeLock.WaitAsync();
            try
            {
                await process.StandardInput.WriteLineAsync(message.ToJsonString());
                await process.StandardInput.FlushAsync();
            }
            finally { _writeLock.Release(); }

            var result = await answer.Task.WaitAsync(timeout);
            if (throwOnError && result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                throw new InvalidOperationException(Str(result, "error") is { Length: > 0 } e ? e : "The speech engine reported an error.");
            return result;
        }
        catch (TimeoutException)
        {
            // Hung, not slow: start over with a fresh process next time.
            Kill(process);
            throw;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private Process EnsureStarted()
    {
        lock (_startLock)
        {
            if (_process is { HasExited: false }) return _process;

            string script = Path.Combine(AppPaths.Program, "src", "worker.js");
            string node = FindNode() ?? throw new InvalidOperationException("The speech engine is missing. Please run VoxPilot-Setup.exe again.");
            var info = new ProcessStartInfo
            {
                FileName = node,
                WorkingDirectory = AppPaths.Program,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
            };
            info.ArgumentList.Add(script);
            info.Environment["VOXPILOT_MODELS_DIR"] = AppPaths.Models;
            info.Environment["VOXPILOT_BUNDLED_MODELS_DIR"] = AppPaths.BundledModels;

            var process = Process.Start(info) ?? throw new InvalidOperationException("The speech engine could not be started.");
            // Recognition must not make the app you are dictating into stutter.
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { /* exited already; reported below */ }
            _process = process;
            _ = Task.Run(() => ReadAnswersAsync(process));
            _ = Task.Run(() => DrainErrorsAsync(process));
            return process;
        }
    }

    /// <summary>The Node.js bundled by the installer, or one on PATH when running from source.</summary>
    private static string? FindNode()
    {
        string name = OperatingSystem.IsWindows() ? "node.exe" : "node"; // the tests also run on Linux
        string bundled = Path.Combine(AppPaths.Program, "runtime", "node", name);
        if (File.Exists(bundled)) return bundled;
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
            .Select(dir => Path.Combine(dir.Trim('"'), name))
            .FirstOrDefault(File.Exists);
    }

    private async Task ReadAnswersAsync(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (!line.StartsWith('{')) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement.Clone();
                    if (Str(root, "event") == "model_status")
                    {
                        var phase = Enum.TryParse(Str(root, "phase"), ignoreCase: true, out ModelPhase p) ? p : ModelPhase.Loading;
                        ModelStatusChanged?.Invoke(new ModelStatus(Str(root, "modelId"), phase, (int)(Num(root, "percent") ?? 0), Str(root, "detail")));
                    }
                    else if (_pending.TryRemove(Str(root, "id"), out var waiting)) waiting.TrySetResult(root);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }

        foreach (var (id, waiting) in _pending)
            if (_pending.TryRemove(id, out _))
                waiting.TrySetException(new InvalidOperationException("The speech engine stopped. It restarts with your next command."));
    }

    /// <summary>A full stderr pipe would block the worker in the middle of a transcription.</summary>
    private async Task DrainErrorsAsync(Process process)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
                if (line.Length > 0) LastError = line.Length > 300 ? line[..300] : line;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Ends the worker to give all its memory back. It starts again when needed.</summary>
    public void Shutdown()
    {
        lock (_startLock)
        {
            if (_process != null) Kill(_process);
            _process = null;
        }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static string ToBase64(short[] pcm)
    {
        var bytes = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
        return Convert.ToBase64String(bytes);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Shutdown();
    }
}
