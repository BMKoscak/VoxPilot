using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using VoxPilot.Services;

namespace VoxPilot.Views;

/// <summary>
/// Click-through layer with the numbers and the mouse grid. Covers the display the user works on; exists only while
/// it is shown, so it costs nothing the rest of the time.
/// </summary>
public partial class OverlayWindow : Window
{
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private readonly NativeOsController _os;
    private readonly System.Drawing.Rectangle _bounds;

    public OverlayWindow(NativeOsController os)
    {
        _os = os;
        _bounds = os.ActiveScreen().Bounds;
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _os.MakeOverlayClickThrough(hwnd);
            // Twice: the first move may change the DPI, which rescales the window.
            for (int i = 0; i < 2; i++) SetWindowPos(hwnd, new IntPtr(-1), _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height, 0x10);
        };
    }

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    public void ShowNumbers(List<UiNumberBadge> badges)
    {
        Show();
        DrawNumbers(Layer, badges.Select(b => (b.Number, (b.ScreenBounds.Left - _bounds.Left) / Scale, (b.ScreenBounds.Top - _bounds.Top) / Scale)),
            _bounds.Width / Scale, _bounds.Height / Scale);
    }

    public void ShowGrid()
    {
        Show();
        DrawGrid(Layer, _bounds.Width / Scale, _bounds.Height / Scale);
    }

    internal static void DrawNumbers(Canvas layer, IEnumerable<(int Number, double X, double Y)> badges, double width, double height)
    {
        layer.Children.Clear();
        foreach (var (number, x, y) in badges)
        {
            var tag = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 0, 5, 1),
                Child = new TextBlock { Text = number.ToString(), FontSize = 13, FontWeight = FontWeights.SemiBold },
            };
            tag.SetResourceReference(Border.BackgroundProperty, "Accent");
            tag.SetResourceReference(Border.BorderBrushProperty, "OnAccent");
            ((TextBlock)tag.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            Canvas.SetLeft(tag, Math.Clamp(x - 10, 2, Math.Max(2, width - 34)));
            Canvas.SetTop(tag, Math.Clamp(y - 10, 2, Math.Max(2, height - 22)));
            layer.Children.Add(tag);
        }
    }

    internal static void DrawGrid(Canvas layer, double width, double height)
    {
        layer.Children.Clear();
        for (int i = 1; i <= 2; i++)
        {
            layer.Children.Add(Line(width * i / 3, 0, width * i / 3, height));
            layer.Children.Add(Line(0, height * i / 3, width, height * i / 3));
        }
        for (int zone = 0; zone < 9; zone++)
        {
            var tag = new Border
            {
                Width = 52, Height = 52, CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(2),
                Child = new TextBlock { Text = (zone + 1).ToString(), FontSize = 24, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            tag.SetResourceReference(Border.BackgroundProperty, "Accent");
            tag.SetResourceReference(Border.BorderBrushProperty, "OnAccent");
            ((TextBlock)tag.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            Canvas.SetLeft(tag, width * (zone % 3 + 0.5) / 3 - 26);
            Canvas.SetTop(tag, height * (zone / 3 + 0.5) / 3 - 26);
            layer.Children.Add(tag);
        }
    }

    private static Line Line(double x1, double y1, double x2, double y2)
    {
        var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = 2, Opacity = 0.85 };
        line.SetResourceReference(Shape.StrokeProperty, "Accent");
        return line;
    }
}
