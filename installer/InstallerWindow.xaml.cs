using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;

namespace VoxPilotInstaller;

public partial class InstallerWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public InstallerWindow()
    {
        InitializeComponent();
        TxtInstallDir.Text = InstallerEngine.DefaultInstallDir;

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            int round = 2;
            int acrylic = 3;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int));
        };

        Loaded += (_, _) =>
        {
            if (Resources["HeroAmbientStoryboard"] is Storyboard sb)
            {
                sb.Begin(this, true);
            }
        };
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        BtnInstall.IsEnabled = false;
        BtnInstall.Content = "Installing VoxPilot 3.3...";
        ProgressPanel.Visibility = Visibility.Visible;

        bool desktop = ChkDesktop.IsChecked == true;
        bool startMenu = ChkStartMenu.IsChecked == true;
        bool autoStart = ChkAutoStart.IsChecked == true;
        bool launch = ChkLaunchNow.IsChecked == true;

        try
        {
            await InstallerEngine.InstallAsync(
                desktop,
                startMenu,
                autoStart,
                launch,
                (msg, pct) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        TxtStatus.Text = msg;
                        TxtPct.Text = $"{pct}%";
                        double targetW = (pct / 100.0) * 405.0;
                        var anim = new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(220))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                        };
                        ProgressFill.BeginAnimation(WidthProperty, anim);
                    });
                });

            BtnInstall.Content = "✓ VoxPilot 3.3 Ready — Launching...";
            await Task.Delay(800);
            Close();
        }
        catch (Exception ex)
        {
            BtnInstall.IsEnabled = true;
            BtnInstall.Content = "Retry Installation  →";
            TxtStatus.Text = $"Error: {ex.Message}";
        }
    }
}
