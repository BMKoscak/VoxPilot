using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VoxPilot.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace VoxPilot.Views;

public partial class ScreenOverlayWindow : Window
{
    private readonly NativeOsController _os;
    private CancellationTokenSource? _glowHideCts;

    public ScreenOverlayWindow(NativeOsController os)
    {
        InitializeComponent();
        _os = os;
        BuildNineZoneGrid();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        _os.MakeOverlayClickThrough(hwnd);
        FitPrimaryMonitor();
    }

    private void FitPrimaryMonitor()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var scr = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        Left = scr.Left / dpi.DpiScaleX;
        Top = scr.Top / dpi.DpiScaleY;
        Width = scr.Width / dpi.DpiScaleX;
        Height = scr.Height / dpi.DpiScaleY;
    }

    /// <summary>
    /// Displays the Claude Computer-Use style ambient screen-edge aurora glow + floating
    /// "✦ VoxPilot is using ..." pill, then fades smoothly out once done.
    /// </summary>
    public async void PulseAgentAction(string actionMessage, int holdMs = 1900)
    {
        _glowHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _glowHideCts = cts;

        FitPrimaryMonitor();
        TxtAgentAction.Text = actionMessage;
        if (!IsVisible) Show();

        var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slideUp = new DoubleAnimation(0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        AgentGlowContainer.BeginAnimation(OpacityProperty, fadeIn);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, slideUp);

        try
        {
            await Task.Delay(holdMs, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(420))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (GridOverlayRoot.Visibility != Visibility.Visible &&
                NumbersCanvas.Visibility != Visibility.Visible &&
                AgentGlowContainer.Opacity < 0.05)
            {
                Hide();
            }
        };
        AgentGlowContainer.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void BuildNineZoneGrid()
    {
        GridOverlayRoot.Children.Clear();
        Brush borderBrush = new SolidColorBrush(Color.FromArgb(150, 56, 189, 248));
        Brush cellBg = new SolidColorBrush(Color.FromArgb(30, 12, 18, 30));
        Brush badgeBg = new SolidColorBrush(Color.FromArgb(230, 15, 23, 42));

        for (int z = 1; z <= 9; z++)
        {
            var cell = new Border
            {
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Background = cellBg
            };

            var pill = new Border
            {
                Background = badgeBg,
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 6, 14, 6),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"Zone {z}",
                    Foreground = Brushes.White,
                    FontSize = 16,
                    FontWeight = FontWeights.Bold
                }
            };

            cell.Child = pill;
            GridOverlayRoot.Children.Add(cell);
        }
    }

    public void ShowNineZoneGrid()
    {
        FitPrimaryMonitor();
        NumbersCanvas.Visibility = Visibility.Collapsed;
        GridOverlayRoot.Visibility = Visibility.Visible;
        if (!IsVisible) Show();
    }

    public void ShowNumberBadges(List<UiNumberBadge> badges)
    {
        FitPrimaryMonitor();
        var dpi = VisualTreeHelper.GetDpi(this);
        var scr = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

        NumbersCanvas.Children.Clear();
        Brush badgeBg = new SolidColorBrush(Color.FromArgb(238, 14, 165, 233));
        Brush badgeBorder = new SolidColorBrush(Color.FromRgb(224, 242, 254));

        foreach (var b in badges)
        {
            double dipX = (b.ScreenBounds.Left - scr.Left) / dpi.DpiScaleX;
            double dipY = (b.ScreenBounds.Top - scr.Top) / dpi.DpiScaleY;

            var tag = new Border
            {
                Background = badgeBg,
                BorderBrush = badgeBorder,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Child = new TextBlock
                {
                    Text = b.Number.ToString(),
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.Bold,
                    FontSize = 12
                }
            };

            Canvas.SetLeft(tag, Math.Max(2, dipX - 4));
            Canvas.SetTop(tag, Math.Max(52, dipY - 6));
            NumbersCanvas.Children.Add(tag);
        }

        GridOverlayRoot.Visibility = Visibility.Collapsed;
        NumbersCanvas.Visibility = Visibility.Visible;
        if (!IsVisible) Show();
    }

    public void HideOverlays()
    {
        GridOverlayRoot.Visibility = Visibility.Collapsed;
        NumbersCanvas.Visibility = Visibility.Collapsed;
        if (AgentGlowContainer.Opacity < 0.05 && IsVisible) Hide();
    }
}
