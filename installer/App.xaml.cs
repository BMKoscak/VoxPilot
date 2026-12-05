using System;
using System.Linq;
using System.Windows;

namespace VoxPilotInstaller;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool silent = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        bool uninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        bool noDesktop = e.Args.Any(a => a.Equals("--no-desktop-shortcut", StringComparison.OrdinalIgnoreCase));
        bool noLaunch = e.Args.Any(a => a.Equals("--no-launch", StringComparison.OrdinalIgnoreCase));

        if (uninstall)
        {
            await InstallerEngine.UninstallAsync();
            if (!silent)
            {
                MessageBox.Show("VoxPilot has been cleanly uninstalled.", "VoxPilot Setup", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }

        if (silent)
        {
            await InstallerEngine.InstallAsync(
                createDesktopShortcut: !noDesktop,
                createStartMenuShortcut: true,
                autoStartWindows: false,
                launchWhenDone: !noLaunch,
                onProgress: null);
            Shutdown(0);
            return;
        }

        var win = new InstallerWindow();
        MainWindow = win;
        win.Show();
    }
}
