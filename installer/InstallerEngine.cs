using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VoxPilotInstaller;

public static class InstallerEngine
{
    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VoxPilot");

    public static async Task<string> InstallAsync(
        bool createDesktopShortcut,
        bool createStartMenuShortcut,
        bool autoStartWindows,
        bool launchWhenDone,
        Action<string, int>? onProgress)
    {
        string installDir = DefaultInstallDir;

        await Task.Run(() =>
        {
            onProgress?.Invoke("Stopping any running VoxPilot instance...", 8);
            foreach (var p in Process.GetProcessesByName("VoxPilot"))
            {
                try { p.Kill(); p.WaitForExit(2000); } catch { }
            }

            Directory.CreateDirectory(installDir);

            onProgress?.Invoke("Extracting native VoxPilot desktop binaries & assets...", 28);
            var asm = Assembly.GetExecutingAssembly();
            string? resName = null;
            foreach (var n in asm.GetManifestResourceNames())
            {
                if (n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase))
                {
                    resName = n;
                    break;
                }
            }
            if (resName == null)
                throw new InvalidOperationException("Embedded installer payload.zip not found.");

            string tmpZip = Path.Combine(Path.GetTempPath(), $"voxpilot_setup_{Guid.NewGuid():N}.zip");
            try
            {
                using (var resStream = asm.GetManifestResourceStream(resName)!)
                using (var fs = File.Create(tmpZip))
                {
                    resStream.CopyTo(fs);
                }
                ZipFile.ExtractToDirectory(tmpZip, installDir, overwriteFiles: true);
            }
            finally
            {
                try { File.Delete(tmpZip); } catch { }
            }

            // Link or install local AI runtime + pre-cached Kokoro & Whisper models
            onProgress?.Invoke("Configuring local Whisper AI & Kokoro-82M human voices...", 58);
            string hintFile = Path.Combine(installDir, "source_cache_hint.txt");
            string? sourceRoot = File.Exists(hintFile) ? File.ReadAllText(hintFile).Trim() : null;

            string targetNodeModules = Path.Combine(installDir, "node_modules");
            string targetModels = Path.Combine(installDir, "models");

            if (!string.IsNullOrWhiteSpace(sourceRoot) && Directory.Exists(sourceRoot))
            {
                string srcNodeModules = Path.Combine(sourceRoot, "node_modules");
                string srcModels = Path.Combine(sourceRoot, "models");

                if (Directory.Exists(srcNodeModules) && !Directory.Exists(targetNodeModules))
                {
                    CreateDirectoryJunction(targetNodeModules, srcNodeModules);
                }
                if (Directory.Exists(srcModels) && !Directory.Exists(targetModels))
                {
                    CreateDirectoryJunction(targetModels, srcModels);
                }
            }

            // Portable fallback for brand-new machines without source cache
            if (!Directory.Exists(targetNodeModules))
            {
                onProgress?.Invoke("Installing ONNX & Kokoro neural runtime...", 72);
                RunHiddenCmd(installDir, "npm.cmd install --omit=dev --no-audit --no-fund");
            }

            onProgress?.Invoke("Registering Windows app, icons & shortcuts...", 86);
            string appExe = Path.Combine(installDir, "app", "VoxPilot.exe");
            string icoPath = Path.Combine(installDir, "Assets", "voxpilot.ico");

            // Copy setup binary as uninstaller
            string uninstallerExe = Path.Combine(installDir, "Uninstall-VoxPilot.exe");
            try
            {
                string? selfExe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe))
                {
                    File.Copy(selfExe, uninstallerExe, overwrite: true);
                }
            }
            catch { }

            // Register in Windows Installed Apps (HKCU — zero UAC needed!)
            using (var uninstallKey = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\VoxPilot"))
            {
                uninstallKey?.SetValue("DisplayName", "VoxPilot Voice OS");
                uninstallKey?.SetValue("DisplayVersion", "3.2.0");
                uninstallKey?.SetValue("Publisher", "VoxPilot");
                uninstallKey?.SetValue("DisplayIcon", icoPath);
                uninstallKey?.SetValue("InstallLocation", installDir);
                uninstallKey?.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall");
                uninstallKey?.SetValue("NoModify", 1, RegistryValueKind.DWord);
                uninstallKey?.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            // Optional Windows Startup registration
            using (var runKey = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (autoStartWindows)
                    runKey?.SetValue("VoxPilot", $"\"{appExe}\"");
                else
                    runKey?.DeleteValue("VoxPilot", throwOnMissingValue: false);
            }

            if (createStartMenuShortcut)
            {
                string startMenuLnk = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    "VoxPilot.lnk");
                CreateWindowsShortcut(startMenuLnk, appExe, Path.Combine(installDir, "app"), icoPath, "VoxPilot — Native Windows Voice OS");
            }

            if (createDesktopShortcut)
            {
                string desktopLnk = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    "VoxPilot.lnk");
                CreateWindowsShortcut(desktopLnk, appExe, Path.Combine(installDir, "app"), icoPath, "VoxPilot — Native Windows Voice OS");
            }

            onProgress?.Invoke("Installation complete!", 100);

            if (launchWhenDone && File.Exists(appExe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = appExe,
                    WorkingDirectory = Path.Combine(installDir, "app"),
                    UseShellExecute = true
                });
            }
        });

        return installDir;
    }

    public static async Task UninstallAsync()
    {
        await Task.Run(() =>
        {
            foreach (var p in Process.GetProcessesByName("VoxPilot"))
            {
                try { p.Kill(); p.WaitForExit(2000); } catch { }
            }

            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\VoxPilot", false);
                using var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                runKey?.DeleteValue("VoxPilot", false);
            }
            catch { }

            string startMenuLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VoxPilot.lnk");
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VoxPilot.lnk");
            try { if (File.Exists(startMenuLnk)) File.Delete(startMenuLnk); } catch { }
            try { if (File.Exists(desktopLnk)) File.Delete(desktopLnk); } catch { }

            string dir = DefaultInstallDir;
            if (Directory.Exists(dir))
            {
                // Remove junctions first without touching target source cache!
                foreach (var sub in new[] { "node_modules", "models" })
                {
                    string jp = Path.Combine(dir, sub);
                    if (Directory.Exists(jp))
                    {
                        RunHiddenCmd(dir, $"rmdir \"{jp}\"");
                    }
                }
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        });
    }

    private static void CreateDirectoryJunction(string linkPath, string targetPath)
    {
        RunHiddenCmd(Path.GetTempPath(), $"mklink /J \"{linkPath}\" \"{targetPath}\"");
    }

    private static void RunHiddenCmd(string workDir, string command)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c {command}",
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi);
        p?.WaitForExit(120000);
    }

    private static void CreateWindowsShortcut(string lnkPath, string targetExe, string workingDir, string iconPath, string description)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = targetExe;
            sc.WorkingDirectory = workingDir;
            if (File.Exists(iconPath)) sc.IconLocation = iconPath;
            sc.Description = description;
            sc.Save();
        }
        catch { }
    }
}
