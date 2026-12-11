using System;
using System.IO;
using System.Text;

namespace VoxPilot.Services;

/// <summary>
/// Local, size-capped log of what the recognizer heard and what VoxPilot did with it
/// (data\recognition-log.txt). Never leaves the PC; used to diagnose "it didn't understand me".
/// </summary>
public static class RecognitionLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();
    private static string? _path;

    public static void Init(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            _path = Path.Combine(dataDir, "recognition-log.txt");
        }
        catch { _path = null; }
    }

    public static void Write(string line)
    {
        string? path = _path;
        if (path == null) return;
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    string old = path + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line.Replace('\n', ' ').Replace('\r', ' ')}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { }
    }
}
