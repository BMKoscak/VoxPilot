using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;

namespace VoxPilot.Services;

public class ThemePalette
{
    public bool IsLight { get; set; }
    public Color Accent { get; set; }
    public Color AccentGlow { get; set; }
    public Color GlassSurface { get; set; }
    public Color CardSurface { get; set; }
    public Color CardHover { get; set; }
    public Color SpecularBorder { get; set; }
    public Color SubtleBorder { get; set; }
    public Color PrimaryText { get; set; }
    public Color SecondaryText { get; set; }
}

/// <summary>
/// Enables native Windows 11 DWM Acrylic / Mica frosted blur behind WPF windows and synchronizes
/// VoxPilot's glass tint, borders, and glow accents with the user's live Windows Accent Color & Light/Dark theme.
/// </summary>
public static class WindowsThemeAndGlassService
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_DEFAULT = 0;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Desktop Acrylic

    public static bool IsWindowsInLightMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
            {
                return val == 1;
            }
        }
        catch { }
        return false;
    }

    public static Color GetUserWindowsAccentColor()
    {
        try
        {
            Color c = SystemParameters.WindowGlassColor;
            // Ensure vibrant readability if system color is too dark or desaturated
            if (c.R < 35 && c.G < 35 && c.B < 35)
                return Color.FromRgb(56, 189, 248);
            return Color.FromRgb(c.R, c.G, c.B);
        }
        catch
        {
            return Color.FromRgb(56, 189, 248);
        }
    }

    public static ThemePalette BuildPalette(string themeMode = "SystemAuto")
    {
        bool useLight = themeMode == "FrostedLight" || (themeMode == "SystemAuto" && IsWindowsInLightMode());
        Color accent = GetUserWindowsAccentColor();

        if (useLight)
        {
            return new ThemePalette
            {
                IsLight = true,
                Accent = accent,
                AccentGlow = Color.FromArgb(95, accent.R, accent.G, accent.B),
                GlassSurface = Color.FromArgb(208, 246, 249, 254),
                CardSurface = Color.FromArgb(190, 255, 255, 255),
                CardHover = Color.FromArgb(235, 255, 255, 255),
                SpecularBorder = Color.FromArgb(180, 255, 255, 255),
                SubtleBorder = Color.FromArgb(42, 15, 23, 42),
                PrimaryText = Color.FromRgb(15, 23, 42),
                SecondaryText = Color.FromRgb(71, 85, 105)
            };
        }

        return new ThemePalette
        {
            IsLight = false,
            Accent = accent,
            AccentGlow = Color.FromArgb(120, accent.R, accent.G, accent.B),
            GlassSurface = Color.FromArgb(92, 10, 16, 28), // Translucent crystal glass so DWM Acrylic blur shines through!
            CardSurface = Color.FromArgb(145, 18, 27, 44),
            CardHover = Color.FromArgb(190, 26, 38, 60),
            SpecularBorder = Color.FromArgb(64, 255, 255, 255),
            SubtleBorder = Color.FromArgb(88, accent.R, accent.G, accent.B),
            PrimaryText = Color.FromRgb(246, 249, 254),
            SecondaryText = Color.FromRgb(156, 172, 194)
        };
    }

    /// <summary>
    /// Enables genuine Windows DWM Acrylic Frosted Glass behind a transparent WPF window
    /// (such as the Top Voice Bar or borderless Studio window).
    /// </summary>
    public static void ApplyAcrylicBlur(Window window, bool isLightMode, bool roundedCorners = true)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            int dark = isLightMode ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int corner = roundedCorners ? DWMWCP_ROUND : DWMWCP_DEFAULT;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // Translucent ABGR gradient tint so Docked & Island modes look genuinely glassy over desktop/wallpaper
            uint tintAbgr = isLightMode ? 0x68F8F5F2u : 0x561E130Cu;
            var accent = new AccentPolicy
            {
                AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = tintAbgr
            };

            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    SizeOfData = size,
                    Data = ptr
                };
                int res = SetWindowCompositionAttribute(hwnd, ref data);
                if (res == 0)
                {
                    accent.AccentState = ACCENT_ENABLE_BLURBEHIND;
                    Marshal.StructureToPtr(accent, ptr, false);
                    SetWindowCompositionAttribute(hwnd, ref data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch { }
    }

    public static void ApplyStudioDwmBackdrop(Window window, bool isLightMode)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            int dark = isLightMode ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            int backdrop = DWMSBT_TRANSIENTWINDOW;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
        catch { }
    }
}
