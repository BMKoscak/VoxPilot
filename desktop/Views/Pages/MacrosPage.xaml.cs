using System.Windows;
using System.Windows.Controls;
using VoxPilot.Models;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class MacrosPage : UserControl
{
    private static readonly (string Id, string Label, string Example)[] Kinds =
    [
        ("LaunchApp", "Open an app or file", "notepad.exe"),
        ("OpenUrl", "Open a web page", "https://example.com"),
        ("TypeText", "Type text", "Kind regards,"),
        ("Shortcut", "Press a shortcut", "new_tab"),
        ("Shell", "Run a command line", "shutdown /s /t 60"),
    ];

    private readonly AssistantHost _host;

    public MacrosPage(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        foreach (var k in Kinds) KindBox.Items.Add(new ComboBoxItem { Content = UiText.T(k.Label), Tag = k.Id });
        KindBox.SelectedIndex = 0;
        Fill();
    }

    private void Fill()
    {
        List.ItemsSource = null;
        List.ItemsSource = _host.Config.CustomMacros;
    }

    private void Kind_Changed(object sender, SelectionChangedEventArgs e) => TargetBox.Tag = Kinds[KindBox.SelectedIndex].Example;

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        string phrase = PhraseBox.Text.Trim(), target = TargetBox.Text.Trim();
        bool complete = phrase.Length > 0 && target.Length > 0;
        AddHint.Text = UiText.T("Fill in what you say and what should happen.");
        AddHint.Visibility = complete ? Visibility.Collapsed : Visibility.Visible;
        if (!complete) return;
        _host.Config.CustomMacros.Insert(0, new VoiceMacro { Phrase = phrase, ActionType = Kinds[KindBox.SelectedIndex].Id, Target = target, SpokenReply = ReplyBox.Text.Trim() });
        _host.SaveConfig();
        PhraseBox.Clear(); TargetBox.Clear(); ReplyBox.Clear();
        Fill();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not VoiceMacro macro) return;
        _host.Config.CustomMacros.Remove(macro);
        _host.SaveConfig();
        Fill();
    }
}
