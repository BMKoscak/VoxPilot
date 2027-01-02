using System.IO;
using System.Text;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Diagnostics;

/// <summary>
/// "VoxPilot.exe --selftest report.txt": checks an installed copy end to end without a microphone. Speaks commands with
/// the offline voice, recognises them again and checks the wake phrase. Used on a clean Windows machine for every release.
/// </summary>
public static class SelfTest
{
    public static async Task RunAsync(string reportPath)
    {
        var report = new StringBuilder();
        int failures = 0;
        void Check(string name, bool ok, string detail)
        {
            report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}: {detail}");
            if (!ok) failures++;
        }

        try
        {
            using var worker = new SpeechWorkerClient();
            var config = new AppConfig { Language = "auto", AutoLanguages = ["en", "sl"], ModelId = "whisper-base" };
            await worker.LoadModelAsync(config.ModelId, 2);
            Check("speech model", true, "loaded");

            foreach (var (say, expect) in new[] { ("Open calculator.", "calculator"), ("Take a screenshot.", "screenshot") })
            {
                var (pcm, rate) = await worker.SpeakOfflineAsync(say, "af_heart", 1.0);
                var heard = await worker.TranscribeAsync(Resample(pcm, rate), config, 2);
                Check($"recognise \"{say}\"", heard.Text.Contains(expect, StringComparison.OrdinalIgnoreCase), $"\"{heard.Text}\" in {heard.LatencyMs} ms");
            }

            var phrases = AssistantHost.WakePhrases(config);
            var (wake, wakeRate) = await worker.SpeakOfflineAsync("Hey pilot.", "am_michael", 1.0);
            var yes = await worker.CheckWakeAsync(Resample(wake, wakeRate), phrases, strict: false, 2);
            Check("wake phrase", yes.Heard, $"{yes.Phrase} {yes.Score:0.00} in {yes.LatencyMs} ms");
            var (talk, talkRate) = await worker.SpeakOfflineAsync("The weather was lovely last week.", "am_michael", 1.0);
            var no = await worker.CheckWakeAsync(Resample(talk, talkRate), phrases, strict: false, 2);
            Check("ignores ordinary talk", !no.Heard, $"{no.Phrase} {no.Score:0.00}");
            report.AppendLine($"worker memory: {worker.MemoryMb} MB");
        }
        catch (Exception ex) { Check("run", false, ex.ToString()); }

        report.AppendLine(failures == 0 ? "SELFTEST PASSED" : $"SELFTEST FAILED: {failures}");
        if (reportPath.Length > 0) await File.WriteAllTextAsync(reportPath, report.ToString());
        Environment.Exit(failures == 0 ? 0 : 1);
    }

    /// <summary>To 16 kHz, with half a second of silence on both sides like a real recording.</summary>
    private static short[] Resample(short[] pcm, int rate)
    {
        int count = (int)((long)pcm.Length * 16000 / rate);
        var result = new short[count + 16000];
        for (int i = 0; i < count; i++)
        {
            double at = (double)i * rate / 16000;
            int a = (int)at, b = Math.Min(pcm.Length - 1, a + 1);
            result[i + 8000] = (short)(pcm[a] + (pcm[b] - pcm[a]) * (at - a));
        }
        return result;
    }
}
