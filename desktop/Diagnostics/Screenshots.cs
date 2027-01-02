using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoxPilot.Core;
using VoxPilot.Models;
using VoxPilot.Services;
using VoxPilot.Views;
using VoxPilot.Views.Pages;

namespace VoxPilot.Diagnostics;

/// <summary>
/// "VoxPilot.exe --screenshots folder": renders the real windows with sample data at 200%. Every build makes these, so
/// layout mistakes show up before a release and the pictures in the README are always the current interface.
/// </summary>
public static class Screenshots
{
    private const double Scale = 2;

    public static void Run(string folder)
    {
        int exitCode = 0;
        // Sample settings must never replace the real ones of whoever runs this.
        Environment.SetEnvironmentVariable("VOXPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "VoxPilot-screenshots"));
        try
        {
            Directory.CreateDirectory(folder);
            HomePage.Activity.Add(new ActivityItem("Open Chrome and then search for recipes", "Searched web for \"recipes\"", "10:24 · 0.9 s"));
            HomePage.Activity.Add(new ActivityItem("Snap left", "Snapped Notes left", "10:22 · 0.7 s"));
            HomePage.Activity.Add(new ActivityItem("Zapri zavihek", "Closed tab", "10:21 · 0.8 s"));
            foreach (string language in new[] { "en", "sl" })
                foreach (string theme in new[] { "Light", "Dark" })
                    RunOne(Path.Combine(folder, $"{language}-{theme.ToLowerInvariant()}"), language, theme);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(folder, "error.txt"), ex.ToString());
            exitCode = 1;
        }
        Environment.Exit(exitCode);
    }

    private static void RunOne(string folder, string language, string theme)
    {
        Directory.CreateDirectory(folder);
        UiText.SetLanguage(language);
        ThemeService.Apply(theme);
        var config = new AppConfig { ThemeMode = theme, UiLanguage = language, AutoLanguages = ["en", "sl"], SetupCompleted = true, HideInFullScreen = false };
        using var host = new AssistantHost(config);
        host.ShowSample(new MachineState(16000, 8, true, true, false, 76), SampleApps());

        foreach (var (name, view, level) in PillStates(language))
        {
            var pill = new PillWindow(host) { Left = 40, Top = 40 };
            pill.Show();
            pill.Preview(view, level);
            Settle();
            Save(pill.PreviewRoot, Path.Combine(folder, $"pill-{name}.png"), new Thickness(16, 8, 16, 16));
            pill.Close();
        }

        foreach (SettingsPage page in Enum.GetValues<SettingsPage>())
        {
            var window = new SettingsWindow(host, null) { Width = 980, Height = 700, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
            window.Show();
            window.Open(page);
            Settle();
            var root = (FrameworkElement)window.Content;
            Save(root, Path.Combine(folder, $"settings-{page.ToString().ToLowerInvariant()}.png"), default);
            if (page == SettingsPage.Home) SaveWithNumbers(root, Path.Combine(folder, "overlay-numbers.png"));
            window.Close();
        }

        // The narrow layout of a small or heavily scaled laptop screen.
        var small = new SettingsWindow(host, null) { Width = 520, Height = 480, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
        small.Show();
        small.Open(SettingsPage.Listening);
        Settle();
        Save((FrameworkElement)small.Content, Path.Combine(folder, "settings-narrow.png"), default);
        small.Close();

        var welcome = new WelcomeWindow(host) { Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
        welcome.Show();
        for (int step = 1; step <= 3; step++)
        {
            welcome.ShowStep(step);
            Settle();
            Save((FrameworkElement)welcome.Content, Path.Combine(folder, $"welcome-{step}.png"), default);
        }
        welcome.Close();
    }

    private static (string, AssistantView, double)[] PillStates(string language) => language == "sl"
        ?
        [
            ("sleeping", new AssistantView(AssistantPhase.Sleeping), 0),
            ("listening", new AssistantView(AssistantPhase.Hearing), 0.6),
            ("working", new AssistantView(AssistantPhase.Working, "Odpri Chrome"), 0),
            ("done", new AssistantView(AssistantPhase.Done, "Odpri Chrome", "Opened Google Chrome"), 0),
            ("undo", new AssistantView(AssistantPhase.Done, "Pripni levo", "Snapped Beležnica left", CanUndo: true), 0),
            ("unknown", new AssistantView(AssistantPhase.NotUnderstood, "Skuhaj kavo", "I don't know that command"), 0),
            ("problem", new AssistantView(AssistantPhase.Problem, "", "No microphone found. Connect one and it starts by itself."), 0),
            ("download", new AssistantView(AssistantPhase.Preparing, "", "Downloading the speech model", Percent: 42), 0),
        ]
        :
        [
            ("sleeping", new AssistantView(AssistantPhase.Sleeping), 0),
            ("listening", new AssistantView(AssistantPhase.Hearing), 0.6),
            ("working", new AssistantView(AssistantPhase.Working, "Open Chrome"), 0),
            ("done", new AssistantView(AssistantPhase.Done, "Open Chrome", "Opened Google Chrome"), 0),
            ("undo", new AssistantView(AssistantPhase.Done, "Snap left", "Snapped Notes left", CanUndo: true), 0),
            ("unknown", new AssistantView(AssistantPhase.NotUnderstood, "Make me a coffee", "I don't know that command"), 0),
            ("answer", new AssistantView(AssistantPhase.Done, "What is 15 percent of 80", "15% of 80 is 12."), 0),
            ("long", new AssistantView(AssistantPhase.Done, "Remind me to send the quarterly report to everyone on the finance team tomorrow morning", "I'll remind you tomorrow at 9:00 AM to send the quarterly report to everyone on the finance team.", CanUndo: true), 0),
            ("problem", new AssistantView(AssistantPhase.Problem, "", "No microphone found. Connect one and it starts by itself."), 0),
            ("download", new AssistantView(AssistantPhase.Preparing, "", "Downloading the speech model", Percent: 42), 0),
        ];

    private static List<DiscoveredApp> SampleApps() =>
        new[] { ("Calculator", ""), ("File Explorer", ""), ("Google Chrome", "browser"), ("Microsoft Edge", ""), ("Notepad", "notes"), ("Paint", ""), ("Spotify", "music"), ("Visual Studio Code", "code, koda"), ("Word", "") }
            .Select(a => new DiscoveredApp { Key = a.Item1, Name = a.Item1, CustomNicknames = a.Item2 }).ToList();

    /// <summary>Lets layout, bindings and short animations finish.</summary>
    private static void Settle()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(260), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void Save(FrameworkElement element, string path, Thickness margin, Visual? extra = null)
    {
        double width = element.ActualWidth + margin.Left + margin.Right, height = element.ActualHeight + margin.Top + margin.Bottom;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (margin == default) dc.DrawRectangle((Brush)Application.Current.Resources["Bg"], null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(-margin.Left, -margin.Top, width, height) },
                null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap((int)(width * Scale), (int)(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        if (extra != null) bitmap.Render(extra);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>The same numbers the overlay draws, placed on the controls of this window.</summary>
    private static void SaveWithNumbers(FrameworkElement root, string path)
    {
        var spots = new List<Point>();
        void Walk(DependencyObject node)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is ButtonBase { IsVisible: true, TemplatedParent: null } or TextBox { IsVisible: true })
                    spots.Add(((FrameworkElement)child).TransformToAncestor(root).Transform(new Point(0, 0)));
                else Walk(child);
            }
        }
        Walk(root);
        var layer = new Canvas { Width = root.ActualWidth, Height = root.ActualHeight };
        OverlayWindow.DrawNumbers(layer, spots.Where(p => p.Y < root.ActualHeight - 20).OrderBy(p => p.Y).ThenBy(p => p.X).Select((p, i) => (i + 1, p.X + 4, p.Y + 4)), root.ActualWidth, root.ActualHeight);
        layer.Measure(new Size(layer.Width, layer.Height));
        layer.Arrange(new Rect(0, 0, layer.Width, layer.Height));
        layer.UpdateLayout();
        Save(root, path, default, layer);
    }
}
