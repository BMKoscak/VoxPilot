using System.Runtime.InteropServices;
using System.Text.Json;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;

/// <summary>
/// How often does a spoken command do the right thing? Runs recorded clips through the same steps as the app: the real
/// speech worker, the second opinion and the command logic, with a pretend Windows at the end.
///   node scripts/eval-voice.js --clips data/eval/commands
///   dotnet run --project tests/VoxPilot.Tests -- --voice data/eval/commands whisper-base [language or part of a command]
/// </summary>
internal static class VoiceEval
{
    private sealed record Clip(string File, string Text, string Lang, string Who);

    public static async Task<int> RunAsync(string folder, string model, string only)
    {
        var clips = JsonSerializer.Deserialize<List<Clip>>(File.ReadAllText(Path.Combine(folder, "clips.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!
            .Where(c => only.Length == 0 || c.Text.Contains(only, StringComparison.OrdinalIgnoreCase) || c.Lang == only).ToList();
        RecognitionLog.Enabled = true; // why a phrase was corrected, or not
        var config = new AppConfig { AutoLanguages = ["en", "sl"], ModelId = model };
        string brainData = Directory.CreateTempSubdirectory("voxpilot-eval").FullName;
        using var worker = new SpeechWorkerClient();
        await worker.LoadModelAsync(model, 2);

        var times = new List<int>();
        var wrong = new List<string>();
        foreach (var clip in clips)
        {
            var pcm = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(folder, clip.File))).ToArray();
            var heard = await worker.TranscribeAsync(pcm, config, 2);
            var os = new FakeWindows();
            string text = heard.Text.Length == 0 ? "" : await CommandRescorer.ImproveAsync(worker, heard.Text, config, false, name => os.FindBestMatchingApp(name, allowSoundAlike: true) != null);
            times.Add(heard.LatencyMs);
            string expected = Act(clip.Text), actual = text.Length == 0 ? "" : Act(text);
            if (expected != actual) wrong.Add($"{clip.Lang}  {clip.Text,-26} heard \"{heard.Text}\"{(text != heard.Text ? $", corrected to \"{text}\"" : "")}  ->  {(actual.Length > 0 ? actual : "nothing")}   ({clip.Who})");
        }

        string Act(string text)
        {
            var os = new FakeWindows();
            var decision = new SmartVoiceBrain(os, brainData).ProcessUtterance(text, ListeningState.Listening, config, new FocusContextInfo { ProcessName = "chrome" });
            // Answers such as the time have no action, and the exact words change every minute.
            return os.Calls.Count > 0 ? os.Last : decision.Handled ? $"{decision.ActionCategory} {decision.OverlayChange}" : "";
        }

        wrong.ForEach(Console.WriteLine);
        times.Sort();
        foreach (var lang in clips.GroupBy(c => c.Lang))
        {
            int bad = wrong.Count(w => w.StartsWith(lang.Key + "  "));
            // Doing the wrong thing is worse than asking again.
            int nothing = wrong.Count(w => w.StartsWith(lang.Key + "  ") && w.Contains("->  nothing"));
            Console.WriteLine($"{model} {lang.Key}: {lang.Count() - bad}/{lang.Count()} right ({100.0 * (lang.Count() - bad) / lang.Count():0}%), {nothing} not understood, {bad - nothing} wrong action");
        }
        Console.WriteLine($"{model}: median {times[times.Count / 2]} ms with 2 threads");
        return 0;
    }
}
