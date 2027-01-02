using System.IO;
using System.Text;

namespace VoxPilot.Services;

/// <summary>
/// Optional local log of what was recognised and what VoxPilot did with it, for answering "why did it not understand me".
/// Off by default, because it contains everything you say while VoxPilot is awake. It never leaves the PC.
/// </summary>
public static class RecognitionLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();

    public static bool Enabled { get; set; }
    public static string FilePath => Path.Combine(AppPaths.Data, "recognition-log.txt");

    public static void Write(string line)
    {
        if (!Enabled) return;
        try
        {
            lock (Gate)
            {
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes) File.Move(FilePath, FilePath + ".1", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line.ReplaceLineEndings(" ")}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Delete()
    {
        foreach (string path in new[] { FilePath, FilePath + ".1" })
            try { File.Delete(path); } catch (IOException) { }
    }
}
