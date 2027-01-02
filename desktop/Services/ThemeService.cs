using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace VoxPilot.Services;

/// <summary>
/// Windows 11 colours for light, dark and high contrast, tinted with the user's accent colour. All controls use these
/// brushes as dynamic resources, so switching the theme restyles open windows at once.
/// </summary>
public static class ThemeService
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int UseImmersiveDarkMode = 20, CaptionColor = 35;

    public static bool IsDark { get; private set; }

    public static void Apply(string mode)
    {
        bool contrast = SystemParameters.HighContrast;
        IsDark = mode switch { "Dark" => true, "Light" => false, _ => WindowsUsesDarkMode() };
        var resources = Application.Current.Resources;
        foreach (var (key, color) in contrast ? HighContrast() : Palette(IsDark))
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
    }

    private static bool WindowsUsesDarkMode()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    /// <summary>Gives a normal window's title bar the colour of its content.</summary>
    public static void ApplyTitleBar(Window window)
    {
        if (window.WindowStyle == WindowStyle.None) return;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref dark, sizeof(int));
        if (Application.Current.Resources["Bg"] is SolidColorBrush { Color: var c } && !SystemParameters.HighContrast)
        {
            int bgr = c.R | c.G << 8 | c.B << 16;
            DwmSetWindowAttribute(hwnd, CaptionColor, ref bgr, sizeof(int)); // ignored before Windows 11
        }
    }

    private static Color Rgb(uint v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    private static Color Argb(uint v) => Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);

    private static Dictionary<string, Color> Palette(bool dark)
    {
        Color accent = dark ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark1;
        // An accent close to the background would hide every switch and button.
        if (Math.Abs(Luminance(accent) - (dark ? 0.02 : 0.9)) < 0.12) accent = dark ? Rgb(0x60CDFF) : Rgb(0x005FB8);
        Color onAccent = Luminance(accent) > 0.35 ? Colors.Black : Colors.White;

        var p = dark
            ? new Dictionary<string, Color>
            {
                ["Bg"] = Rgb(0x202020), ["CardBg"] = Rgb(0x2B2B2B), ["CardHover"] = Rgb(0x323232), ["Stroke"] = Rgb(0x3A3A3A),
                ["Control"] = Rgb(0x373737), ["ControlHover"] = Rgb(0x3E3E3E), ["ControlPressed"] = Rgb(0x313131), ["ControlStroke"] = Rgb(0x484848),
                ["ControlEdge"] = Rgb(0x9A9A9A), ["Input"] = Rgb(0x2D2D2D), ["Subtle"] = Argb(0x0FFFFFFF), ["SubtleHover"] = Argb(0x18FFFFFF),
                ["Text"] = Colors.White, ["Text2"] = Rgb(0xC8C8C8), ["Text3"] = Rgb(0x9D9D9D),
                ["Pill"] = Rgb(0x2C2C2C), ["PillStroke"] = Rgb(0x4A4A4A), ["Popup"] = Rgb(0x2C2C2C),
                ["Good"] = Rgb(0x6CCB5F), ["Warn"] = Rgb(0xFCE100), ["Bad"] = Rgb(0xFF99A4), ["OnStatus"] = Colors.Black,
                ["WarnBg"] = Rgb(0x433519),
            }
            : new Dictionary<string, Color>
            {
                ["Bg"] = Rgb(0xF3F3F3), ["CardBg"] = Rgb(0xFBFBFB), ["CardHover"] = Rgb(0xF6F6F6), ["Stroke"] = Rgb(0xE5E5E5),
                ["Control"] = Rgb(0xFEFEFE), ["ControlHover"] = Rgb(0xF7F7F7), ["ControlPressed"] = Rgb(0xF2F2F2), ["ControlStroke"] = Rgb(0xD1D1D1),
                ["ControlEdge"] = Rgb(0x868686), ["Input"] = Colors.White, ["Subtle"] = Argb(0x09000000), ["SubtleHover"] = Argb(0x10000000),
                ["Text"] = Rgb(0x1A1A1A), ["Text2"] = Rgb(0x5D5D5D), ["Text3"] = Rgb(0x767676),
                ["Pill"] = Rgb(0xFCFCFC), ["PillStroke"] = Rgb(0xD0D0D0), ["Popup"] = Rgb(0xFCFCFC),
                ["Good"] = Rgb(0x0F7B0F), ["Warn"] = Rgb(0x9D5D00), ["Bad"] = Rgb(0xC42B1C), ["OnStatus"] = Colors.White,
                ["WarnBg"] = Rgb(0xFFF4CE),
            };
        p["Accent"] = accent;
        p["AccentHover"] = Mix(accent, dark ? Colors.Black : Colors.White, 0.1);
        p["AccentPressed"] = Mix(accent, dark ? Colors.Black : Colors.White, 0.2);
        p["AccentSoft"] = Color.FromArgb(dark ? (byte)0x33 : (byte)0x1F, accent.R, accent.G, accent.B);
        p["OnAccent"] = onAccent;
        return p;
    }

    private static Dictionary<string, Color> HighContrast()
    {
        Color bg = SystemColors.WindowColor, text = SystemColors.WindowTextColor, hi = SystemColors.HighlightColor, onHi = SystemColors.HighlightTextColor;
        IsDark = Luminance(bg) < 0.5;
        var p = new Dictionary<string, Color>();
        foreach (string k in new[] { "Bg", "CardBg", "CardHover", "Control", "ControlHover", "ControlPressed", "Input", "Pill", "Popup", "OnStatus", "Subtle", "WarnBg" }) p[k] = bg;
        foreach (string k in new[] { "Stroke", "ControlStroke", "ControlEdge", "PillStroke", "Text", "Text2", "Text3", "Good", "Warn", "Bad" }) p[k] = text;
        foreach (string k in new[] { "Accent", "AccentHover", "AccentPressed" }) p[k] = hi;
        p["AccentSoft"] = p["SubtleHover"] = bg;
        p["OnAccent"] = onHi;
        return p;
    }

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static double Luminance(Color c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }
}
