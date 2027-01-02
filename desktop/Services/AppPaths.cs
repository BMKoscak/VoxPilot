using System.IO;

namespace VoxPilot.Services;

/// <summary>
/// Where things live. Program files are replaced on every update, so settings, logs and downloaded speech models are
/// kept apart from them in %LocalAppData%\VoxPilot.
/// </summary>
public static class AppPaths
{
    /// <summary>Folder with the speech worker (src), its packages and the bundled Node.js.</summary>
    public static string Program { get; } = FindProgramRoot();

    public static string Data { get; } = ResolveDataDir();

    public static string Config => Path.Combine(Data, "settings.json");
    public static string Models => Path.Combine(Data, "models");
    /// <summary>Models shipped with the installer, so VoxPilot works right after setup without a download.</summary>
    public static string BundledModels => Path.Combine(Program, "models");

    private static string FindProgramRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "src", "worker.js"))) return dir.FullName;
        return AppContext.BaseDirectory;
    }

    private static string ResolveDataDir()
    {
        string? custom = Environment.GetEnvironmentVariable("VOXPILOT_DATA_DIR");
        string dir = !string.IsNullOrWhiteSpace(custom)
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxPilot");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Brings settings and reminders over from 3.x, which kept them inside the program folder.</summary>
    public static void ImportFromOlderVersion()
    {
        string old = Path.Combine(Program, "data");
        CopyIfMissing(Path.Combine(old, "desktop_config.json"), Config);
        CopyIfMissing(Path.Combine(old, "assistant_schedule.json"), Path.Combine(Data, "assistant_schedule.json"));
    }

    private static void CopyIfMissing(string from, string to)
    {
        try { if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
