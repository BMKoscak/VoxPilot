using System;
using System.Linq;
using System.Threading;
using System.Windows;
using VoxPilot.Services;
using VoxPilot.Views;

namespace VoxPilot;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--eval-commands", StringComparison.OrdinalIgnoreCase)))
        {
            CommandEval.RunAndExit();
            return;
        }

        _singleInstanceMutex = new Mutex(true, "VoxPilot_NativeDesktop_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        var topBar = new TopVoiceBarWindow();
        MainWindow = topBar;
        topBar.Show();

        // If launched with --studio flag, also open the Control Studio window immediately
        foreach (var arg in e.Args)
        {
            if (string.Equals(arg, "--studio", StringComparison.OrdinalIgnoreCase))
            {
                topBar.OpenControlStudio(0);
                break;
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
