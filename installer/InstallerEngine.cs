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
            StopRunningInstances(installDir);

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

            // Older builds shipped a pointer to the developer's source folder; it is no longer used.
            try { File.Delete(Path.Combine(installDir, "source_cache_hint.txt")); } catch { }

            // Install the speech runtime (Whisper / Kokoro / ONNX) with the Node.js bundled in the payload,
            // so the PC does not need Node.js installed.
            EnsureSpeechRuntime(installDir, onProgress);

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
                uninstallKey?.SetValue("DisplayVersion", "3.3.0");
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
            StopRunningInstances(DefaultInstallDir);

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

    /// <summary>
    /// Stops VoxPilot and any node.exe running from the install folder (the speech worker),
    /// otherwise the bundled node.exe is locked and cannot be overwritten on upgrade.
    /// </summary>
    private static void StopRunningInstances(string installDir)
    {
        foreach (var p in Process.GetProcessesByName("VoxPilot"))
        {
            try { p.Kill(entireProcessTree: true); p.WaitForExit(3000); } catch { }
        }
        string prefix = Path.GetFullPath(installDir).TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcessesByName("node"))
        {
            try
            {
                string? exe = p.MainModule?.FileName;
                if (exe != null && exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
            }
            catch { }
        }
    }

    private static readonly string[] RuntimeMarkers =
    {
        @"node_modules\@huggingface\transformers\package.json",
        @"node_modules\kokoro-js\package.json",
        @"node_modules\msedge-tts\package.json",
        @"node_modules\onnxruntime-node\bin\napi-v3\win32\x64",
    };

    private static bool IsSpeechRuntimeReady(string installDir)
    {
        foreach (var marker in RuntimeMarkers)
        {
            string p = Path.Combine(installDir, marker);
            if (!File.Exists(p) && !Directory.Exists(p)) return false;
        }
        return true;
    }

    private static void EnsureSpeechRuntime(string installDir, Action<string, int>? onProgress)
    {
        string nodeDir = Path.Combine(installDir, "runtime", "node");
        string nodeExe = Path.Combine(nodeDir, "node.exe");
        string npmCli = Path.Combine(nodeDir, "node_modules", "npm", "bin", "npm-cli.js");
        if (!File.Exists(nodeExe) || !File.Exists(npmCli))
            throw new InvalidOperationException("The installer is incomplete: the bundled Node.js runtime is missing. Please download VoxPilot-Setup.exe again.");

        if (IsSpeechRuntimeReady(installDir))
        {
            onProgress?.Invoke("Speech runtime already installed.", 80);
            return;
        }

        // A leftover link from an older install (pointing at a folder that no longer exists) must be
        // removed as a link only; never let npm delete through it.
        string nodeModules = Path.Combine(installDir, "node_modules");
        var nmInfo = new DirectoryInfo(nodeModules);
        if (nmInfo.Exists && nmInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try { nmInfo.Delete(); } catch { }
        }

        onProgress?.Invoke("Downloading the speech runtime (needs internet, takes a few minutes)...", 60);

        var psi = new ProcessStartInfo
        {
            FileName = nodeExe,
            WorkingDirectory = installDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(npmCli);
        psi.ArgumentList.Add("ci");
        psi.ArgumentList.Add("--omit=dev");
        // Dependencies need no install scripts on Windows x64 (ONNX Runtime and sharp ship prebuilt binaries);
        // skipping them avoids msedge-tts' "npx only-allow pnpm" and any native build attempts.
        psi.ArgumentList.Add("--ignore-scripts");
        psi.ArgumentList.Add("--no-audit");
        psi.ArgumentList.Add("--no-fund");
        psi.ArgumentList.Add("--loglevel=error");
        psi.Environment["PATH"] = nodeDir + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");
        psi.Environment["npm_config_update_notifier"] = "false";

        var errorTail = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void Keep(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            errorTail.Enqueue(line.Trim());
            while (errorTail.Count > 6) errorTail.TryDequeue(out _);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the bundled Node.js runtime.");
        proc.OutputDataReceived += (_, e) => Keep(e.Data);
        proc.ErrorDataReceived += (_, e) => Keep(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var sw = Stopwatch.StartNew();
        var limit = TimeSpan.FromMinutes(20);
        while (!proc.WaitForExit(1000))
        {
            if (sw.Elapsed > limit)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new InvalidOperationException("Downloading the speech runtime timed out. Check your internet connection and click Retry.");
            }
            // Creep from 60% towards 84% while npm works.
            int pct = 60 + (int)(24 * (1 - Math.Exp(-sw.Elapsed.TotalSeconds / 90)));
            onProgress?.Invoke($"Downloading the speech runtime... {(int)sw.Elapsed.TotalMinutes}:{sw.Elapsed.Seconds:00}", pct);
        }
        proc.WaitForExit();

        if (proc.ExitCode != 0 || !IsSpeechRuntimeReady(installDir))
        {
            string detail = string.Join(" ", errorTail);
            if (detail.Length > 400) detail = detail[^400..];
            throw new InvalidOperationException(
                $"Could not install the speech runtime (npm exit code {proc.ExitCode}). Check your internet connection and click Retry. {detail}".Trim());
        }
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
