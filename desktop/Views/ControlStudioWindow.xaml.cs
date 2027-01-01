using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VoxPilot.Models;
using VoxPilot.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace VoxPilot.Views;

public partial class ControlStudioWindow : Window
{
    private readonly TopVoiceBarWindow _bar;
    private VoicePersona? _editingVoice;
    private bool _suppressUiEvents;
    private bool _forceClosing;

    private static readonly (string code, string label)[] Languages =
    {
        ("auto", "Auto-Detect Language (99 Languages)"),
        ("en", "English"),
        ("es", "Español (Spanish)"),
        ("de", "Deutsch (German)"),
        ("fr", "Français (French)"),
        ("it", "Italiano (Italian)"),
        ("pt", "Português (Portuguese)"),
        ("nl", "Nederlands (Dutch)"),
        ("pl", "Polski (Polish)"),
        ("cs", "Čeština (Czech)"),
        ("sk", "Slovenčina (Slovak)"),
        ("sl", "Slovenščina (Slovenian)"),
        ("hr", "Hrvatski (Croatian)"),
        ("sr", "Српски / Srpski (Serbian)"),
        ("ru", "Русский (Russian)"),
        ("uk", "Українська (Ukrainian)"),
        ("tr", "Türkçe (Turkish)"),
        ("ar", "العربية (Arabic)"),
        ("hi", "हिन्दी (Hindi)"),
        ("zh", "中文 (Chinese)"),
        ("ja", "日本語 (Japanese)"),
        ("ko", "한국어 (Korean)")
    };

    public ControlStudioWindow(TopVoiceBarWindow bar)
    {
        InitializeComponent();
        _bar = bar;

        SourceInitialized += (_, _) => ApplyStudioGlassTheme(_bar.CurrentPalette);
        _bar.OnThemeChanged += ApplyStudioGlassTheme;
        _bar.OnActivityLogged += OnBarActivity;
        Closing += OnStudioClosing;
        Loaded += (_, _) =>
        {
            PopulateAllTabs();
            ApplyStudioGlassTheme(_bar.CurrentPalette);
            ApplyLocalizedUi(UiLocalizationService.Get(_bar.Config.EffectiveUiLanguage));
        };
    }

    public void ApplyLocalizedUi(LocalizedStrings loc)
    {
        if (!IsLoaded) return;
        // Translate every static label of the Studio (not just the 4 nav buttons), then the nav buttons
        // from the richer per-language packs.
        UiText.ApplyToTree(this, Lang);
        NavApps.Content = loc.NavApps;
        NavVoices.Content = loc.NavVoices;
        NavContext.Content = loc.NavContext;
        NavModels.Content = loc.NavModels;
        UpdateVoiceSliderLabels();
        if (LblVad != null)
        {
            LblVad.Text = $"{T("Microphone Speech Sensitivity Gate")}: {_bar.Config.VadThreshold:0.000}";
            LblHold.Text = $"{T("End-of-Speech Pause Cutoff")}: {_bar.Config.SilenceHoldMs} ms";
        }
    }

    private string Lang => _bar.Config.EffectiveUiLanguage;
    private string T(string english) => UiText.T(english, Lang);

    /// <summary>Re-translates item templates (app rows, macro rows) after lists are regenerated.</summary>
    private void RetranslateSoon()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() => UiText.ApplyToTree(this, Lang)));
    }

    private void ApplyStudioGlassTheme(ThemePalette p)
    {
        // Studio inputs, dropdowns, and title buttons are drawn for the dark glass palette.
        // Following a light Windows theme painted the window white and left those controls unreadable.
        var studio = WindowsThemeAndGlassService.BuildPalette("GlassDark");
        WindowsThemeAndGlassService.ApplyStudioDwmBackdrop(this, false);

        Background = new SolidColorBrush(Color.FromArgb(235, 8, 13, 22));
        StudioOuterShell.Background = new SolidColorBrush(Color.FromArgb(242, 10, 16, 28));
        StudioOuterShell.BorderBrush = new SolidColorBrush(studio.SubtleBorder);
        Foreground = new SolidColorBrush(studio.PrimaryText);
        TxtWindowBrand.Foreground = new SolidColorBrush(studio.PrimaryText);

        BtnThemeCycle.Content = _bar.Config.ThemeMode switch
        {
            "GlassDark" => "Bar: dark",
            "FrostedLight" => "Bar: light",
            _ => "Bar theme"
        };
    }

    private void BtnThemeCycle_Click(object sender, RoutedEventArgs e)
    {
        _bar.Config.ThemeMode = _bar.Config.ThemeMode switch
        {
            "SystemAuto" => "GlassDark",
            "GlassDark" => "FrostedLight",
            _ => "SystemAuto"
        };
        _bar.SaveAndSyncConfig();
    }

    private void BtnWinMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnWinMax_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnWinClose_Click(object sender, RoutedEventArgs e) => Hide();

    public void ForceClose()
    {
        _forceClosing = true;
        Close();
    }

    private void OnStudioClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceClosing)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _bar.OnActivityLogged -= OnBarActivity;
            _bar.OnThemeChanged -= ApplyStudioGlassTheme;
        }
    }

    public void SelectTab(int index)
    {
        PanelApps.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelVoices.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelContext.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelModels.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        Brush activeNavBg = new SolidColorBrush(Color.FromArgb(52, _bar.CurrentPalette.Accent.R, _bar.CurrentPalette.Accent.G, _bar.CurrentPalette.Accent.B));
        var navButtons = new[] { NavApps, NavVoices, NavContext, NavModels };
        var studio = WindowsThemeAndGlassService.BuildPalette("GlassDark");
        for (int i = 0; i < navButtons.Length; i++)
        {
            navButtons[i].Background = i == index ? activeNavBg : System.Windows.Media.Brushes.Transparent;
            navButtons[i].Foreground = new SolidColorBrush(i == index ? studio.PrimaryText : studio.SecondaryText);
        }

        // Smooth 220ms CubicEase page slide-in + fade
        var slide = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0.28, 1.0, TimeSpan.FromMilliseconds(220));
        StageSlide.BeginAnimation(TranslateTransform.YProperty, slide);
        AnimatedStage.BeginAnimation(OpacityProperty, fade);

        if (index == 0) RefreshAppsList();
        if (index == 1) VoiceEditorScroll?.ScrollToHome();
        if (index == 3) RefreshTelemetryLabel();
        RetranslateSoon();
    }

    private void NavApps_Click(object sender, RoutedEventArgs e) => SelectTab(0);
    private void NavVoices_Click(object sender, RoutedEventArgs e) => SelectTab(1);
    private void NavContext_Click(object sender, RoutedEventArgs e) => SelectTab(2);
    private void NavModels_Click(object sender, RoutedEventArgs e) => SelectTab(3);

    private void PopulateAllTabs()
    {
        _suppressUiEvents = true;
        try
        {
            RefreshAppsList();
            PopulateVoicesTab();
            PopulateContextTab();
            PopulateModelsTab();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    #region Tab 0: Installed Apps & Custom Voice Nicknames

    public void RefreshAppsList()
    {
        string q = (TxtAppSearch?.Text ?? "").Trim();
        var all = _bar.OsController.InstalledApps;
        IEnumerable<DiscoveredApp> filtered = all;

        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = all.Where(a =>
                a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (a.CustomNicknames ?? "").Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var shown = filtered.ToList();
        LstApps.ItemsSource = shown;
        LblAppCount.Text = string.IsNullOrWhiteSpace(q)
            ? $"{all.Count} {T("apps recognized")}"
            : $"{shown.Count} of {all.Count}";
        if (IsLoaded) RetranslateSoon();
    }

    private void TxtAppSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtAppSearchHint != null)
            TxtAppSearchHint.Visibility = string.IsNullOrEmpty(TxtAppSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshAppsList();
    }

    private void TxtSimulateCmd_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtSimulateHint != null)
            TxtSimulateHint.Visibility = string.IsNullOrEmpty(TxtSimulateCmd.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TxtMacroPhrase_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtMacroPhraseHint != null)
            TxtMacroPhraseHint.Visibility = string.IsNullOrEmpty(TxtMacroPhrase.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TxtMacroTarget_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtMacroTargetHint != null)
            TxtMacroTargetHint.Visibility = string.IsNullOrEmpty(TxtMacroTarget.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TxtMacroReply_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtMacroReplyHint != null)
            TxtMacroReplyHint.Visibility = string.IsNullOrEmpty(TxtMacroReply.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnRescanApps_Click(object sender, RoutedEventArgs e)
    {
        LblAppCount.Text = T("Scanning...");
        await _bar.OsController.ScanInstalledAppsAsync(_bar.Config);
        RefreshAppsList();
    }

    private void BtnSaveAppAlias_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is DiscoveredApp app)
        {
            string cleaned = (app.CustomNicknames ?? "").Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
                _bar.Config.AppNicknames.Remove(app.Key);
            else
                _bar.Config.AppNicknames[app.Key] = cleaned;

            _bar.SaveAndSyncConfig();
            LblAppCount.Text = $"{T("Saved alias for")} {app.Name} ✓";
        }
    }

    private void BtnLaunchAppRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is DiscoveredApp app)
        {
            _bar.OsController.LaunchDiscoveredApp(app);
        }
    }

    #endregion

    #region Tab 1: Lifelike Human Talkback Voices

    private void PopulateVoicesTab()
    {
        ChkTalkbackMaster.IsChecked = _bar.Config.TalkbackEnabled;
        var voices = _bar.Config.GetAllVoices();
        LstVoices.ItemsSource = voices;
        var active = _bar.Config.GetActiveVoice();
        LstVoices.SelectedItem = active;
        LoadPersonaToEditor(active);
    }

    private void LstVoices_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstVoices.SelectedItem is VoicePersona vp)
        {
            LoadPersonaToEditor(vp);
        }
    }

    private void LoadPersonaToEditor(VoicePersona vp)
    {
        _editingVoice = vp;
        bool prevSuppress = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            TxtVoiceName.Text = vp.Name;
            int speakerIdx = 0;
            for (int i = 0; i < CmbKokoroSpeaker.Items.Count; i++)
            {
                if (CmbKokoroSpeaker.Items[i] is ComboBoxItem cbi &&
                    string.Equals(cbi.Tag?.ToString(), vp.KokoroVoiceId, StringComparison.OrdinalIgnoreCase))
                {
                    speakerIdx = i;
                    break;
                }
            }
            CmbKokoroSpeaker.SelectedIndex = speakerIdx;

            SldSpeed.Value = vp.Speed;
            SldVol.Value = vp.Volume;
            SldBass.Value = vp.BassDb;
            SldPitch.Value = vp.PitchSemitones;
            TxtVoicePrefix.Text = vp.PrefixPhrase ?? "";
            ChkUseClip.IsChecked = vp.UseCustomClip;
            LblClipPath.Text = vp.CustomClipPath ?? "";
            BtnDeleteVoice.Visibility = vp.BuiltIn ? Visibility.Collapsed : Visibility.Visible;
            UpdateVoiceSliderLabels();
        }
        finally
        {
            _suppressUiEvents = prevSuppress;
        }
    }

    private void VoiceSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UpdateVoiceSliderLabels();
    }

    private void UpdateVoiceSliderLabels()
    {
        if (LblSpeed == null) return;
        LblSpeed.Text = $"{T("Pace")}: {SldSpeed.Value:0.00}x";
        LblVol.Text = $"{T("Volume")}: {Math.Round(SldVol.Value)}%";
        LblBass.Text = $"{T("Warmth")}: {(SldBass.Value > 0 ? "+" : "")}{SldBass.Value:0.0} dB";
        LblPitch.Text = $"{T("Pitch")}: {(SldPitch.Value > 0 ? "+" : "")}{SldPitch.Value:0.0} st";
    }

    private VoicePersona BuildPersonaFromEditor()
    {
        string kokoroId = (CmbKokoroSpeaker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "af_heart";
        string speakerLabel = (CmbKokoroSpeaker.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Kokoro Human Voice";

        return new VoicePersona
        {
            Id = _editingVoice?.Id ?? Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(TxtVoiceName.Text) ? "Custom Human Voice" : TxtVoiceName.Text.Trim(),
            Subtitle = $"Kokoro Human Voice • {speakerLabel.Split('—')[0].Trim()}",
            BuiltIn = _editingVoice?.BuiltIn ?? false,
            Engine = "kokoro",
            KokoroVoiceId = kokoroId,
            PitchSemitones = SldPitch.Value,
            Speed = SldSpeed.Value,
            BassDb = SldBass.Value,
            Volume = (int)Math.Round(SldVol.Value),
            PrefixPhrase = TxtVoicePrefix.Text.Trim(),
            CustomClipPath = LblClipPath.Text,
            UseCustomClip = ChkUseClip.IsChecked == true
        };
    }

    private void BtnNewVoice_Click(object sender, RoutedEventArgs e)
    {
        LoadPersonaToEditor(new VoicePersona
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..6],
            Name = "My Personal Assistant",
            Subtitle = "Custom Human Voice",
            BuiltIn = false,
            Engine = "kokoro",
            KokoroVoiceId = "af_bella",
            Speed = 1.03,
            Volume = 95
        });
    }

    private async void BtnPreviewVoice_Click(object sender, RoutedEventArgs e)
    {
        BtnPreviewVoice.IsEnabled = false;
        BtnPreviewVoice.Content = T("Speaking...");
        try
        {
            var p = BuildPersonaFromEditor();
            string lang = _bar.Config.EffectiveUiLanguage;
            var loc = UiLocalizationService.Get(lang);
            string sample = TxtSampleSpeech.Text.Trim();
            if (string.IsNullOrWhiteSpace(sample) ||
                (lang != "en" && sample.StartsWith("Hey! I'm right here", StringComparison.OrdinalIgnoreCase)))
            {
                sample = loc.ReplyAwake;
            }
            await _bar.AudioService.SpeakTalkbackAsync(sample, p, _bar.WhisperClient, lang);
        }
        finally
        {
            BtnPreviewVoice.IsEnabled = true;
            BtnPreviewVoice.Content = T("▶ Audition Human Voice");
        }
    }

    private async void BtnRecClip_Click(object sender, RoutedEventArgs e)
    {
        BtnRecClip.IsEnabled = false;
        BtnRecClip.Content = T("Recording 3s...");
        try
        {
            string outFile = Path.Combine(AppContext.BaseDirectory, "voice_clips", $"clip_{DateTime.Now:HHmmss}.wav");
            await _bar.AudioService.RecordThreeSecondClipAsync(outFile);
            LblClipPath.Text = outFile;
            ChkUseClip.IsChecked = true;
        }
        catch (Exception ex)
        {
            LblClipPath.Text = ex.Message;
        }
        finally
        {
            BtnRecClip.IsEnabled = true;
            BtnRecClip.Content = T("● Record 3s Mic Clip");
        }
    }

    private void BtnSaveVoice_Click(object sender, RoutedEventArgs e)
    {
        var edited = BuildPersonaFromEditor();
        bool modifiedFromBuiltIn = edited.BuiltIn &&
            (Math.Abs(edited.PitchSemitones) > 0.05 || Math.Abs(edited.BassDb) > 0.1 || !string.IsNullOrWhiteSpace(edited.PrefixPhrase) || edited.UseCustomClip);

        if (modifiedFromBuiltIn)
        {
            edited.Id = "custom-" + Guid.NewGuid().ToString("N")[..6];
            edited.BuiltIn = false;
            if (!edited.Name.Contains("(Custom)")) edited.Name += " (Custom)";
        }

        if (!edited.BuiltIn)
        {
            int idx = _bar.Config.CustomVoices.FindIndex(v => v.Id == edited.Id);
            if (idx >= 0) _bar.Config.CustomVoices[idx] = edited;
            else _bar.Config.CustomVoices.Add(edited);
        }

        _bar.Config.ActiveVoiceId = edited.Id;
        _bar.SaveAndSyncConfig();
        PopulateVoicesTab();
    }

    private void BtnDeleteVoice_Click(object sender, RoutedEventArgs e)
    {
        if (_editingVoice == null || _editingVoice.BuiltIn) return;
        _bar.Config.CustomVoices.RemoveAll(v => v.Id == _editingVoice.Id);
        _bar.Config.ActiveVoiceId = "heart";
        _bar.SaveAndSyncConfig();
        PopulateVoicesTab();
    }

    private void ChkTalkbackMaster_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        _bar.Config.TalkbackEnabled = ChkTalkbackMaster.IsChecked == true;
        _bar.SaveAndSyncConfig();
    }

    #endregion

    #region Tab 2: Smart Context, Standby & Macros

    private void PopulateContextTab()
    {
        ChkAutoCap.IsChecked = _bar.Config.AutoCapitalizeDictation;
        TxtWakePhrases.Text = string.Join(", ", _bar.Config.WakePhrases);
        TxtSleepPhrases.Text = string.Join(", ", _bar.Config.StandbyPhrases);
        LstMacros.ItemsSource = null;
        LstMacros.ItemsSource = _bar.Config.CustomMacros;
        if (IsLoaded) RetranslateSoon();
    }

    private void ChkAutoCap_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        _bar.Config.AutoCapitalizeDictation = ChkAutoCap.IsChecked == true;
        _bar.SaveAndSyncConfig();
    }

    private void BtnSaveStandbyPhrases_Click(object sender, RoutedEventArgs e)
    {
        _bar.Config.WakePhrases = TxtWakePhrases.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        _bar.Config.StandbyPhrases = TxtSleepPhrases.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        _bar.SaveAndSyncConfig();
    }

    private void BtnSimulateCmd_Click(object sender, RoutedEventArgs e)
    {
        string cmd = TxtSimulateCmd.Text.Trim();
        if (string.IsNullOrWhiteSpace(cmd)) return;
        TxtSimulateCmd.Clear();
        _bar.ExecuteRecognizedSpeech(cmd, 1);
    }

    private void OnBarActivity(string transcript, string feedback, int latencyMs)
    {
        Dispatcher.BeginInvoke(() =>
        {
            LstHistory.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] \"{transcript}\" → {feedback} ({latencyMs}ms)");
            while (LstHistory.Items.Count > 50) LstHistory.Items.RemoveAt(LstHistory.Items.Count - 1);
        });
    }

    private void BtnAddMacro_Click(object sender, RoutedEventArgs e)
    {
        string phrase = TxtMacroPhrase.Text.Trim();
        string target = TxtMacroTarget.Text.Trim();
        if (string.IsNullOrWhiteSpace(phrase) || string.IsNullOrWhiteSpace(target)) return;

        string kind = (CmbMacroType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "LaunchApp";
        _bar.Config.CustomMacros.Insert(0, new VoiceMacro
        {
            Phrase = phrase,
            ActionType = kind,
            Target = target,
            SpokenReply = TxtMacroReply.Text.Trim(),
            Enabled = true
        });

        TxtMacroPhrase.Clear();
        TxtMacroTarget.Clear();
        TxtMacroReply.Clear();
        _bar.SaveAndSyncConfig();
        PopulateContextTab();
    }

    private void BtnDeleteMacro_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is VoiceMacro m)
        {
            _bar.Config.CustomMacros.Remove(m);
            _bar.SaveAndSyncConfig();
            PopulateContextTab();
        }
    }

    #endregion

    #region Tab 3: Local AI Models, Languages & Windows UI Blend

    private void PopulateModelsTab()
    {
        // Populate physical Microphone Input Devices
        CmbInputMic.Items.Clear();
        int selMicIdx = 0;
        var mics = _bar.AudioService.GetInputMicrophones();
        for (int i = 0; i < mics.Count; i++)
        {
            string micName = !_bar.AudioService.HasInputDevice() && mics[i].Id < 0
                ? "No microphone found"
                : mics[i].Name;
            CmbInputMic.Items.Add(new ComboBoxItem { Content = $"🎙  {micName}", Tag = mics[i].Id });
            if (mics[i].Id == _bar.Config.InputDeviceId) selMicIdx = i;
        }
        CmbInputMic.SelectedIndex = selMicIdx;
        if (LblMicHint != null)
        {
            LblMicHint.Text = _bar.AudioService.HasInputDevice()
                ? ""
                : "No microphone found. Plug one in, then rescan or restart VoxPilot.";
        }

        foreach (ComboBoxItem item in CmbModel.Items)
        {
            if (string.Equals(item.Tag?.ToString(), _bar.Config.ModelId, StringComparison.OrdinalIgnoreCase))
            {
                CmbModel.SelectedItem = item;
                break;
            }
        }
        if (CmbModel.SelectedIndex < 0) CmbModel.SelectedIndex = 0;

        CmbLanguage.Items.Clear();
        int selLangIdx = 0;
        for (int i = 0; i < Languages.Length; i++)
        {
            CmbLanguage.Items.Add(new ComboBoxItem { Content = Languages[i].label, Tag = Languages[i].code });
            if (Languages[i].code == _bar.Config.Language) selLangIdx = i;
        }
        CmbLanguage.SelectedIndex = selLangIdx;
        TxtAutoLanguages.Text = string.Join(", ", _bar.Config.AutoLanguages ?? new List<string>());

        ChkTranslateEng.IsChecked = _bar.Config.TranslateToEnglish;
        ChkEcoMode.IsChecked = _bar.Config.EcoMode;
        ChkReserveDock.IsChecked = _bar.Config.DockReserveWorkArea && !_bar.Config.CompactPillMode;

        SldVad.Value = _bar.Config.VadThreshold;
        SldHold.Value = _bar.Config.SilenceHoldMs;
        LblVad.Text = $"{T("Microphone Speech Sensitivity Gate")}: {_bar.Config.VadThreshold:0.000}";
        LblHold.Text = $"{T("End-of-Speech Pause Cutoff")}: {_bar.Config.SilenceHoldMs} ms";

        RefreshTelemetryLabel();
    }

    private void TxtAutoLanguages_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        var codes = TxtAutoLanguages.Text
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant())
            .Where(c => c.Length is >= 2 and <= 3)
            .Distinct()
            .ToList();
        if (codes.Count == 0) codes = AppConfig.DefaultAutoLanguages();
        _bar.Config.AutoLanguages = codes;
        TxtAutoLanguages.Text = string.Join(", ", codes);
        _bar.SaveAndSyncConfig();
    }

    private void CmbInputMic_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        if (CmbInputMic.SelectedItem is ComboBoxItem cbi && cbi.Tag is int devId)
        {
            _bar.Config.InputDeviceId = devId;
            _bar.AudioService.SwitchMicrophoneDevice(devId);
            _bar.SaveAndSyncConfig();
            LblModelStatus.Text = $"✓ {T("Switched input device to")} {cbi.Content}";
        }
    }

    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        string lang = (CmbLanguage.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        _bar.Config.Language = lang;
        if (lang != "auto")
        {
            // Remember the language for auto-detect too, so switching back to Auto still prefers it.
            _bar.Config.LastDetectedLanguage = lang;
            _bar.Config.AutoLanguages ??= new List<string>();
            if (!_bar.Config.AutoLanguages.Contains(lang)) _bar.Config.AutoLanguages.Insert(0, lang);
            TxtAutoLanguages.Text = string.Join(", ", _bar.Config.AutoLanguages);
        }
        _bar.SaveAndSyncConfig();

        var loc = UiLocalizationService.Get(_bar.Config.EffectiveUiLanguage);
        ApplyLocalizedUi(loc);
        if (_bar.Config.TalkbackEnabled)
        {
            _ = _bar.AudioService.SpeakTalkbackAsync(loc.ReplyAwake, _bar.Config.GetActiveVoice(), _bar.WhisperClient, _bar.Config.EffectiveUiLanguage);
        }
    }

    private async void BtnApplyModel_Click(object sender, RoutedEventArgs e)
    {
        string modelId = (CmbModel.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "whisper-tiny";
        string lang = (CmbLanguage.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";

        _bar.Config.ModelId = modelId;
        _bar.Config.Language = lang;
        _bar.Config.TranslateToEnglish = ChkTranslateEng.IsChecked == true;
        _bar.SaveAndSyncConfig();

        LblModelStatus.Text = $"{T("Loading")} {modelId} {T("on local CPU...")}";
        try
        {
            await _bar.WhisperClient.LoadModelAsync(modelId, _bar.Config.EcoMode, _bar.Config.GetActiveVoice().KokoroVoiceId);
            LblModelStatus.Text = $"✓ {modelId} + Kokoro Human Voice active offline ({lang}).";
        }
        catch (Exception ex)
        {
            LblModelStatus.Text = $"Model notice: {ex.Message}";
        }
    }

    private void PerfOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        _bar.Config.EcoMode = ChkEcoMode.IsChecked == true;
        _bar.Config.DockReserveWorkArea = ChkReserveDock.IsChecked == true;
        if (_bar.Config.DockReserveWorkArea) _bar.Config.CompactPillMode = false;
        _bar.SaveAndSyncConfig();
        _bar.ApplyBarPositionAndDock();
    }

    private void VadSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        _bar.Config.VadThreshold = SldVad.Value;
        _bar.Config.SilenceHoldMs = (int)Math.Round(SldHold.Value);
        LblVad.Text = $"{T("Microphone Speech Sensitivity Gate")}: {_bar.Config.VadThreshold:0.000}";
        LblHold.Text = $"{T("End-of-Speech Pause Cutoff")}: {_bar.Config.SilenceHoldMs} ms";
        _bar.SaveAndSyncConfig();
    }

    private void RefreshTelemetryLabel()
    {
        var (_, availMb, _, appMb) = _bar.OsController.GetMemoryTelemetry();
        string modeStr = _bar.CurrentPalette.IsLight ? "Windows light theme" : "Windows dark theme";
        LblRamTelemetry.Text = $"VoxPilot is using {appMb} MB. {availMb} MB of memory is free.\nThe top bar follows the {modeStr}.";
    }

    #endregion
}
