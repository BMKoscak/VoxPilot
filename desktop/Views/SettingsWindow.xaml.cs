using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using VoxPilot.Services;
using VoxPilot.Views.Pages;

namespace VoxPilot.Views;

public enum SettingsPage { Home, Commands, Listening, Speech, Replies, Apps, Macros, System }

/// <summary>A page of Settings. Pages exist only while they are visible.</summary>
public interface ISettingsPage
{
    void OnShown() { }
    void OnHidden() { }
}

public partial class SettingsWindow : Window
{
    private const double CompactWidth = 700;

    private readonly AssistantHost _host;
    private readonly PillWindow? _pill;
    private ISettingsPage? _current;

    public SettingsWindow(AssistantHost host, PillWindow? pill)
    {
        _host = host;
        _pill = pill;
        InitializeComponent();

        // Leave room for the taskbar on a small or heavily scaled laptop screen.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width, work.Width - 40);
        Height = Math.Min(Height, work.Height - 40);

        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);
        SizeChanged += (_, _) =>
        {
            bool compact = ActualWidth < CompactWidth;
            NavColumn.Width = new GridLength(compact ? 60 : 236);
            Nav.Tag = compact ? "Compact" : null; // icons only, see NavItem
        };
        Closed += (_, _) => _current?.OnHidden();
    }

    public void Open(SettingsPage page)
    {
        RadioButton[] items = [NavHome, NavCommands, NavListening, NavSpeech, NavReplies, NavApps, NavMacros, NavSystem];
        items[(int)page].IsChecked = true;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        _current?.OnHidden();
        UserControl page =
            sender == NavHome ? new HomePage(_host, this) :
            sender == NavCommands ? new CommandsPage(_host) :
            sender == NavListening ? new ListeningPage(_host) :
            sender == NavSpeech ? new SpeechPage(_host) :
            sender == NavReplies ? new RepliesPage(_host) :
            sender == NavApps ? new AppsPage(_host) :
            sender == NavMacros ? new MacrosPage(_host) :
            new SystemPage(_host, _pill);
        Page.Content = page;
        _current = page as ISettingsPage;
        _current?.OnShown();
        PageScroll.ScrollToTop();
        if (_host.Plan.Animations)
            Page.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(140)));
    }
}
