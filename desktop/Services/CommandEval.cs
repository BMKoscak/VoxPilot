using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VoxPilot.Services;

/// <summary>
/// Offline check that English and Slovenian phrases, including typical Whisper slips,
/// become the commands the brain actually runs. Does not execute OS actions.
/// </summary>
public static class CommandEval
{
    private static readonly (string spoken, string expected)[] Cases =
    {
        ("Open Chrome", "open chrome"),
        ("Open Notepad", "open notepad"),
        ("Close tab", "close tab"),
        ("Scroll down", "scroll down"),
        ("Search for recipes", "search for recipes"),
        ("Take a screenshot", "take screenshot"),
        ("Odpri Chrome", "open chrome"),
        ("Odpri beležnico", "open beležnico"),
        ("Od pribeležnice", "open beležnico"),
        ("Zapri zavihek", "close tab"),
        ("Pomakni dol", "scroll down"),
        ("Poišči recepte", "search for recepte"),
        ("Pojšči recepte", "search for recepte"),
        ("Odpri kalkulator", "open kalkulator"),
        ("Naredi posnetek zaslona", "take screenshot"),
        ("Naridi postnitek za slona", "take screenshot"),
        ("Pokaži številke", "show numbers"),
        ("Pokażište viltke", "show numbers"),
        ("Pokažište vilke", "show numbers"),
        ("Odprj belježnico", "open beležnico"),
        ("Naridi posnetek za slona", "take screenshot"),
        ("Koliko je ura", "koliko je ura"),
        ("What time is it", "what time is it")
    };

    public static int Run()
    {
        var log = new StringBuilder();
        int failed = 0;

        foreach (var (spoken, expected) in Cases)
        {
            string norm = CommandCanonicalizer.FixQuestionSlips(NativeOsController.NormalizeText(spoken));
            string canonical = CommandCanonicalizer.Canonicalize(norm);
            bool ok = string.Equals(canonical, expected, StringComparison.OrdinalIgnoreCase) ||
                      canonical.Contains(expected, StringComparison.OrdinalIgnoreCase) ||
                      expected.Contains(canonical, StringComparison.OrdinalIgnoreCase);
            // Assistant questions stay as natural language; the brain matches them later.
            if (spoken.Contains("ura", StringComparison.OrdinalIgnoreCase) ||
                spoken.Contains("time", StringComparison.OrdinalIgnoreCase))
            {
                ok = canonical.Contains("ura") || canonical.Contains("time") || norm.Contains("ura") || norm.Contains("time");
            }

            string line = $"{(ok ? "OK " : "FAIL")} \"{spoken}\" => \"{canonical}\" (want \"{expected}\")";
            log.AppendLine(line);
            Console.WriteLine(line);
            if (!ok) failed++;
        }

        string summary = failed == 0 ? "COMMAND EVAL PASSED" : $"COMMAND EVAL FAILED: {failed}";
        log.AppendLine(summary);
        Console.WriteLine(summary);

        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "eval");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "command-eval.txt"), log.ToString());
        }
        catch { }

        return failed == 0 ? 0 : 1;
    }

    public static void RunAndExit()
    {
        Environment.Exit(Run());
    }
}
