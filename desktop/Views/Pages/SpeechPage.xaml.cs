using System.Windows;
using System.Windows.Controls;
using VoxPilot.Core;
using VoxPilot.Services;

namespace VoxPilot.Views.Pages;

public partial class SpeechPage : UserControl, ISettingsPage
{
    public static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"), ("sl", "Slovenščina"), ("de", "Deutsch"), ("hr", "Hrvatski"), ("it", "Italiano"), ("es", "Español"),
        ("fr", "Français"), ("pt", "Português"), ("nl", "Nederlands"), ("pl", "Polski"), ("cs", "Čeština"), ("sk", "Slovenčina"),
        ("hu", "Magyar"), ("sr", "Srpski"), ("ro", "Română"), ("el", "Ελληνικά"), ("sv", "Svenska"), ("tr", "Türkçe"), ("uk", "Українська"),
        ("ru", "Русский"), ("ar", "العربية"), ("hi", "हिन्दी"), ("zh", "中文"), ("ja", "日本語"), ("ko", "한국어"), ("vi", "Tiếng Việt"),
    ];

    private static readonly (string Id, string Name, string Hint)[] ModelList =
    [
        ("whisper-tiny", "Whisper Tiny", "41 MB. Fastest. Good for English commands on old laptops, weak in other languages."),
        ("whisper-base", "Whisper Base", "77 MB. The best balance, tuned for English and Slovenian commands."),
        ("whisper-small", "Whisper Small", "250 MB. More accurate dictation, about four times slower."),
        ("parakeet-v3", "Parakeet v3", "670 MB. The best for longer dictation, with punctuation, in 25 European languages. Needs 12 GB of memory."),
    ];

    private readonly AssistantHost _host;
    private bool _loading = true;

    public SpeechPage(AssistantHost host)
    {
        _host = host;
        InitializeComponent();
        Load();
    }

    public static string ModelName(string id) => ModelList.FirstOrDefault(m => m.Id == id).Name ?? id;

    public void OnShown() => _host.ModelStatusChanged += OnStatus;
    public void OnHidden() => _host.ModelStatusChanged -= OnStatus;

    private void Load()
    {
        _loading = true;
        var config = _host.Config;
        LanguageBox.Items.Add(new ComboBoxItem { Content = UiText.T("Automatic"), Tag = "auto" });
        foreach (var (code, name) in Languages) LanguageBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == config.Language) + 1);

        foreach (var (code, name) in Languages)
        {
            var check = new CheckBox { Content = name, Tag = code, IsChecked = config.EffectiveAutoLanguages.Contains(code), Margin = new Thickness(0, 4, 18, 4) };
            check.SetResourceReference(ForegroundProperty, "Text");
            check.Click += LanguageCheck_Click;
            LanguageChecks.Children.Add(check);
        }
        TranslateSwitch.IsChecked = config.TranslateToEnglish;

        bool englishOnly = config.EffectiveAutoLanguages is ["en"] || config.Language == "en";
        string recommended = PowerPlan.RecommendedModel(_host.Machine, englishOnly);
        foreach (var (id, name, hint) in ModelList)
        {
            var card = new RadioButton
            {
                Style = (Style)FindResource("ChoiceCard"), GroupName = "Model",
                Content = id == recommended ? $"{name}  ·  {UiText.T("suits this computer")}" : name,
                Tag = UiText.T(hint), IsChecked = id == config.ModelId,
            };
            // Shown, but not selectable where it would push the laptop into swapping.
            if (id == "parakeet-v3" && id != config.ModelId) card.IsEnabled = PowerPlan.CanRunParakeet(_host.Machine);
            card.Checked += async (_, _) => { if (!_loading) await _host.ChangeModelAsync(id); };
            Models.Children.Add(card);
        }
        _loading = false;
    }

    private void OnStatus(ModelStatus status) => Dispatcher.BeginInvoke(() =>
    {
        StatusCard.Visibility = Visibility.Visible;
        StatusBar.Visibility = status.Phase == ModelPhase.Downloading ? Visibility.Visible : Visibility.Collapsed;
        StatusBar.Value = status.Percent;
        StatusText.Text = string.Format(UiText.T(status.Phase switch
        {
            ModelPhase.Downloading => "Downloading {0}: {1}%",
            ModelPhase.Loading => "Loading {0}",
            ModelPhase.Ready => "{0} is ready",
            _ => "{0} could not be loaded. Check the internet connection and choose it again.",
        }), ModelName(status.ModelId), status.Percent);
    });

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        _host.Config.Language = code;
        if (code != "auto") _host.Config.LastDetectedLanguage = code;
        _host.SaveConfig();
    }

    private void LanguageCheck_Click(object sender, RoutedEventArgs e)
    {
        var picked = LanguageChecks.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        if (picked.Count == 0) { ((CheckBox)sender).IsChecked = true; return; }
        _host.Config.AutoLanguages = picked;
        _host.SaveConfig();
    }

    private void Translate_Click(object sender, RoutedEventArgs e)
    {
        _host.Config.TranslateToEnglish = TranslateSwitch.IsChecked == true;
        _host.SaveConfig();
    }
}
