using System.Diagnostics;
using LaLaLand.Interop;
using LaLaLand.Models;
using LaLaLand.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace LaLaLand.Views;

public sealed partial class SettingsWindow : Window
{
    private readonly SettingsService _settings;
    private readonly HotkeyService _hotkeys;
    private readonly LyricsService _lyrics;
    private readonly Dictionary<HotkeyAction, (Button Button, TextBlock Warning)> _hotkeyRows = new();
    private HotkeyAction? _recording;
    // True until Load() finishes: controls raise ValueChanged while InitializeComponent() creates them (e.g. a
    // Slider clamping 0 up to its Minimum), and those must never be written back as user changes.
    private bool _loading = true;
    private bool _updatingSettings;
    private bool _dialogOpen;

    public SettingsWindow(SettingsService settings, HotkeyService hotkeys, LyricsService lyrics)
    {
        _settings = settings;
        _hotkeys = hotkeys;
        _lyrics = lyrics;
        InitializeComponent();
        Nav.SelectedItem = Nav.MenuItems[0];

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);

        var hwnd = WindowNative.GetWindowHandle(this);
        var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
        appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "LaLaLand-v2.ico"));
        double scale = Native.GetDpiForWindow(hwnd) / 96.0;
        var size = new SizeInt32((int)(860 * scale), (int)(760 * scale));
        var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        appWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2,
            Math.Min(size.Width, work.Width), Math.Min(size.Height, work.Height)));

        VersionText.Text = $"版本 {typeof(App).Assembly.GetName().Version?.ToString(3)} · 轻量、置顶的音乐灵动岛";
        BuildSolidColorPresets();
        BuildHotkeyRows();
        Load();
        NameControls(Nav.Content as UIElement, null);
        InitUpdates();
        InitQuota();
        InitLyricAppearance();
        InitLyricsManagement();

        _hotkeys.ConflictsChanged += UpdateHotkeyRows;
        _settings.Changed += OnExternalSettingsChanged;
        Closed += (_, _) =>
        {
            _hotkeys.ConflictsChanged -= UpdateHotkeyRows;
            _settings.Changed -= OnExternalSettingsChanged;
            StopRecording();
        };
    }

    public void BringToFront()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Native.SetForegroundWindow(hwnd);
    }

    private void Load()
    {
        _loading = true;
        var s = _settings.Current;

        PositionBox.SelectedIndex = s.Position switch
        {
            IslandPosition.TopLeft => 1,
            IslandPosition.TopRight => 2,
            IslandPosition.BottomLeft => 3,
            IslandPosition.BottomCenter => 4,
            IslandPosition.BottomRight => 5,
            _ => 0,
        };

        DisplayBox.Items.Clear();
        DisplayBox.Items.Add("主显示器");
        var displays = DisplayArea.FindAll();
        for (int i = 0; i < displays.Count; i++)
            DisplayBox.Items.Add($"显示器 {i + 1}（{displays[i].OuterBounds.Width}×{displays[i].OuterBounds.Height}）");
        DisplayBox.SelectedIndex = s.DisplayIndex >= 0 && s.DisplayIndex < displays.Count ? s.DisplayIndex + 1 : 0;

        OffsetXBox.Value = s.OffsetX;
        OffsetYBox.Value = s.OffsetY;
        CollapsedStyleBox.SelectedIndex = (int)s.CollapsedStyle;
        CollapsedWidthSlider.Value = s.CollapsedWidth;
        ExpandedWidthSlider.Value = s.ExpandedWidth;
        FitLyricsToggle.IsOn = s.FitCollapsedToLyrics;
        TwoLineToggle.IsOn = s.CollapsedTwoLineLyrics;
        CollapsedShowTranslationToggle.IsOn = s.CollapsedShowTranslation;
        LoadLyricAppearance();
        ThemeBox.SelectedIndex = (int)s.Theme;
        MaterialBox.SelectedIndex = (int)s.Material;
        var solidColor = Controls.LyricColors.Parse(s.SolidColor);
        SolidColorPicker.Color = solidColor;
        UpdateSolidColorUi(s.SolidColor);
        SolidColorCard.Visibility = s.Material == IslandMaterial.Solid ? Visibility.Visible : Visibility.Collapsed;
        CornerRadiusSlider.Value = s.CornerRadius;
        DimSlider.Value = Math.Round(s.BackdropDim * 100);
        ScaleSlider.Value = Math.Round(s.Scale * 100);
        VisualizerToggle.IsOn = s.ShowVisualizer;
        DropletToggle.IsOn = s.DropletEffect;
        MotionBox.SelectedIndex = (int)s.Motion;
        FlowToggle.IsOn = s.LyricFlowAroundCover;
        SweepToggle.IsOn = s.WordSweep;

        HoverDelaySlider.Value = s.HoverExpandDelayMs;
        CollapseDelaySlider.Value = s.CollapseDelayMs;
        PeekToggle.IsOn = s.PeekOnTrackChange;
        ClickLyricsToggle.IsOn = s.ClickToShowLyrics;
        HideIdleToggle.IsOn = s.HideWhenIdle;
        HidePanelToggle.IsOn = !s.IsIslandVisible;
        ClickThroughToggle.IsOn = s.ClickThroughLocked;
        TopmostToggle.IsOn = s.TopmostGuard;
        YieldFullscreenToggle.IsOn = s.YieldToExclusiveFullscreen;
        GamePresentationBox.SelectedIndex = (int)s.GamePresentation;
        VolumeStepSlider.Value = Math.Round(s.VolumeStep * 100);
        StartupToggle.IsOn = StartupService.IsEnabled;
        AutoUpdateToggle.IsOn = s.AutoCheckUpdates;
        LoadTools(s);
            LoadQuota(s);

        SourceBox.SelectedIndex = (int)s.Source;

        LyricsToggle.IsOn = s.LyricsEnabled;
        TranslationToggle.IsOn = s.ShowTranslation;
        RomajiToggle.IsOn = s.ShowRomaji;
        NeteaseProviderBox.IsChecked = s.EnableNeteaseLyrics;
        QqProviderBox.IsChecked = s.EnableQqMusicLyrics;
        LrclibProviderBox.IsChecked = s.EnableLrclibLyrics;
        KugouProviderBox.IsChecked = s.EnableKugouLyrics;
        LyricPreferenceBox.SelectedIndex = (int)s.LyricPreference;
        LyricOffsetSlider.Value = s.LyricOffsetMs;

        UpdateSliderLabels();
        UpdateDependentStates();
        UpdateHotkeyRows();
        _loading = false;
    }

    // ---------------------------------------------------------------- handlers

    internal void MutateSettings(Action<AppSettings> mutate)
    {
        _updatingSettings = true;
        try { _settings.Update(mutate); }
        finally { _updatingSettings = false; }
        UpdateDependentStates();
    }

    private void OnExternalSettingsChanged(SettingsArea areas)
    {
        if (_updatingSettings || _lyricsClosed)
            return;
        if (DispatcherQueue.HasThreadAccess)
            SyncFromSettings();
        else
            DispatcherQueue.TryEnqueue(SyncFromSettings);
    }

    private void SyncFromSettings()
    {
        if (_lyricsClosed)
            return;
        bool loading = _loading;
        _loading = true;
        try
        {
            var s = _settings.Current;
            PositionBox.SelectedIndex = s.Position switch
            {
                IslandPosition.TopLeft => 1,
                IslandPosition.TopRight => 2,
                IslandPosition.BottomLeft => 3,
                IslandPosition.BottomCenter => 4,
                IslandPosition.BottomRight => 5,
                _ => 0,
            };
            var displays = DisplayArea.FindAll();
            if (DisplayBox.Items.Count != displays.Count + 1)
            {
                DisplayBox.Items.Clear();
                DisplayBox.Items.Add("主显示器");
                for (int i = 0; i < displays.Count; i++)
                    DisplayBox.Items.Add($"显示器 {i + 1}（{displays[i].OuterBounds.Width}×{displays[i].OuterBounds.Height}）");
            }
            DisplayBox.SelectedIndex = s.DisplayIndex >= 0 && s.DisplayIndex < displays.Count ? s.DisplayIndex + 1 : 0;
            OffsetXBox.Value = s.OffsetX;
            OffsetYBox.Value = s.OffsetY;
            CollapsedStyleBox.SelectedIndex = (int)s.CollapsedStyle;
            FitLyricsToggle.IsOn = s.FitCollapsedToLyrics;
            TwoLineToggle.IsOn = s.CollapsedTwoLineLyrics;
            CollapsedShowTranslationToggle.IsOn = s.CollapsedShowTranslation;
            CollapsedWidthSlider.Value = s.CollapsedWidth;
            ExpandedWidthSlider.Value = s.ExpandedWidth;
            ScaleSlider.Value = Math.Round(s.Scale * 100);

            MaterialBox.SelectedIndex = (int)s.Material;
            ThemeBox.SelectedIndex = (int)s.Theme;
            SolidColorPicker.Color = Controls.LyricColors.Parse(s.SolidColor);
            UpdateSolidColorUi(s.SolidColor);
            SolidColorCard.Visibility = s.Material == IslandMaterial.Solid ? Visibility.Visible : Visibility.Collapsed;
            CornerRadiusSlider.Value = s.CornerRadius;
            DimSlider.Value = Math.Round(s.BackdropDim * 100);
            VisualizerToggle.IsOn = s.ShowVisualizer;
            DropletToggle.IsOn = s.DropletEffect;
            MotionBox.SelectedIndex = (int)s.Motion;
            FlowToggle.IsOn = s.LyricFlowAroundCover;
            SweepToggle.IsOn = s.WordSweep;

            HidePanelToggle.IsOn = !s.IsIslandVisible;
            ClickThroughToggle.IsOn = s.ClickThroughLocked;
            HoverDelaySlider.Value = s.HoverExpandDelayMs;
            CollapseDelaySlider.Value = s.CollapseDelayMs;
            PeekToggle.IsOn = s.PeekOnTrackChange;
            ClickLyricsToggle.IsOn = s.ClickToShowLyrics;
            HideIdleToggle.IsOn = s.HideWhenIdle;
            TopmostToggle.IsOn = s.TopmostGuard;
            YieldFullscreenToggle.IsOn = s.YieldToExclusiveFullscreen;
            GamePresentationBox.SelectedIndex = (int)s.GamePresentation;
            StartupToggle.IsOn = StartupService.IsEnabled;

            SourceBox.SelectedIndex = (int)s.Source;
            VolumeStepSlider.Value = Math.Round(s.VolumeStep * 100);

            LyricsToggle.IsOn = s.LyricsEnabled;
            TranslationToggle.IsOn = s.ShowTranslation;
            RomajiToggle.IsOn = s.ShowRomaji;
            NeteaseProviderBox.IsChecked = s.EnableNeteaseLyrics;
            QqProviderBox.IsChecked = s.EnableQqMusicLyrics;
            LrclibProviderBox.IsChecked = s.EnableLrclibLyrics;
            KugouProviderBox.IsChecked = s.EnableKugouLyrics;
            LyricPreferenceBox.SelectedIndex = (int)s.LyricPreference;
            LyricOffsetSlider.Value = s.LyricOffsetMs;
            LyricFontSizeSlider.Value = Math.Clamp(s.LyricFontSize, 12, 28);
            LyricsHeightSlider.Value = Math.Clamp(s.LyricsPanelHeight, 160, 420);
            AutoUpdateToggle.IsOn = s.AutoCheckUpdates;
            LoadTools(s);
            LoadQuota(s);

            UpdateSliderLabels();
            UpdateDependentStates();
            UpdateLyricPreview();
        }
        finally
        {
            _loading = loading;
        }
    }

    private void UpdateSliderLabels()
    {
        CollapsedWidthValue.Text = $"{CollapsedWidthSlider.Value:0} dp";
        ExpandedWidthValue.Text = $"{ExpandedWidthSlider.Value:0} dp";
        ScaleValue.Text = $"{ScaleSlider.Value:0}%";
        CornerRadiusValue.Text = $"{CornerRadiusSlider.Value:0} px";
        DimValue.Text = $"{DimSlider.Value:0}%";
        HoverDelayValue.Text = $"{HoverDelaySlider.Value:0} ms";
        CollapseDelayValue.Text = $"{CollapseDelaySlider.Value:0} ms";
        VolumeStepValue.Text = $"{VolumeStepSlider.Value:0}%";
        int offset = (int)Math.Round(LyricOffsetSlider.Value);
        LyricOffsetValue.Text = $"{offset:+0;-0;0} ms";
        ResetGlobalOffsetButton.IsEnabled = _settings.Current.LyricsEnabled && offset != 0;
        LyricFontSizeValue.Text = $"{LyricFontSizeSlider.Value:0} pt";
        LyricsHeightValue.Text = $"{LyricsHeightSlider.Value:0} dp";
    }

    private void UpdateDependentStates()
    {
        var s = _settings.Current;
        bool hasCollapsedLyrics = s.CollapsedStyle != CollapsedStyle.CoverAndControls;
        SetCardState(FitLyricsCard, FitLyricsToggle, hasCollapsedLyrics);
        SetCardState(TwoLineCard, TwoLineToggle, hasCollapsedLyrics && s.FitCollapsedToLyrics);
        SetCardState(CollapsedShowTranslationCard, CollapsedShowTranslationToggle, hasCollapsedLyrics && s.LyricsEnabled);
        SetCardState(CollapsedWidthCard, CollapsedWidthSlider, hasCollapsedLyrics);
        SetCardState(VisualizerCard, VisualizerToggle, s.CollapsedStyle == CollapsedStyle.CoverAndLyric);
        SetCardState(DimCard, DimSlider, s.Material is not (IslandMaterial.Solid or IslandMaterial.Transparent));
        SetCardState(TranslationCard, TranslationToggle, s.LyricsEnabled);
        SetCardState(RomajiCard, RomajiToggle, s.LyricsEnabled);
        foreach (Control control in new Control[] { FocusBox, ShortBreakBox, LongBreakBox, RoundsBox, AutoContinueToggle, TimerSoundToggle })
            control.IsEnabled = s.TimerEnabled;
        SetCardState(GlobalOffsetCard, LyricOffsetSlider, s.LyricsEnabled);
        ResetGlobalOffsetButton.IsEnabled = s.LyricsEnabled && (int)Math.Round(LyricOffsetSlider.Value) != 0;

        static void SetCardState(Border card, Control control, bool enabled)
        {
            control.IsEnabled = enabled;
            card.Opacity = enabled ? 1 : 0.5;
        }
    }

    private void OnPositionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;
        var position = PositionBox.SelectedIndex switch
        {
            1 => IslandPosition.TopLeft,
            2 => IslandPosition.TopRight,
            3 => IslandPosition.BottomLeft,
            4 => IslandPosition.BottomCenter,
            5 => IslandPosition.BottomRight,
            _ => IslandPosition.TopCenter,
        };
        MutateSettings(s => s.Position = position);
    }

    private void OnDisplayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && DisplayBox.SelectedIndex >= 0)
            MutateSettings(s => s.DisplayIndex = DisplayBox.SelectedIndex - 1);
    }

    private void OnOffsetChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue))
            return;
        MutateSettings(s =>
        {
            if (double.IsFinite(OffsetXBox.Value)) s.OffsetX = OffsetXBox.Value;
            if (double.IsFinite(OffsetYBox.Value)) s.OffsetY = OffsetYBox.Value;
        });
    }

    private void OnCollapsedStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && CollapsedStyleBox.SelectedIndex >= 0)
            MutateSettings(s => s.CollapsedStyle = (CollapsedStyle)CollapsedStyleBox.SelectedIndex);
    }

    private static readonly (string Name, string Hex)[] SolidColors =
    [
        ("曜石黑", "#FF000000"),
        ("深空灰", "#FF1E1F24"),
        ("午夜蓝", "#FF101B33"),
        ("松石绿", "#FF0F2A2A"),
        ("勃艮第", "#FF2E1018"),
        ("暮光紫", "#FF221634"),
    ];

    private void BuildSolidColorPresets()
    {
        if (SolidColorPresets.Children.Count > 0)
            return;
        foreach (var (name, hex) in SolidColors)
        {
            var color = Controls.LyricColors.Parse(hex);
            var button = new Button
            {
                Padding = new Thickness(3),
                MinWidth = 0,
                MinHeight = 0,
                CornerRadius = new CornerRadius(6),
                Content = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(color),
                    BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                },
            };
            ToolTipService.SetToolTip(button, name);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => SolidColorPicker.Color = color;
            SolidColorPresets.Children.Add(button);
        }
    }

    private void UpdateSolidColorUi(string hex)
    {
        var color = Controls.LyricColors.Parse(hex);
        var shortHex = Controls.LyricColors.Hex(color);
        var fullHex = $"#FF{shortHex[1..]}";
        SolidColorSwatch.Background = new SolidColorBrush(color);
        var preset = Array.Find(SolidColors, c => c.Hex.Equals(fullHex, StringComparison.OrdinalIgnoreCase));
        SolidColorHex.Text = string.IsNullOrEmpty(preset.Name) ? shortHex : $"{preset.Name} · {shortHex}";
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && ThemeBox.SelectedIndex >= 0)
            MutateSettings(s => s.Theme = (IslandTheme)ThemeBox.SelectedIndex);
    }

    private void OnDragPositionClick(object sender, RoutedEventArgs e)
    {
        App.ArmIslandDrag();
    }

    private void OnMaterialChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MaterialBox.SelectedIndex < 0)
            return;
        var material = (IslandMaterial)MaterialBox.SelectedIndex;
        SolidColorCard.Visibility = material == IslandMaterial.Solid ? Visibility.Visible : Visibility.Collapsed;
        MutateSettings(s => s.Material = material);
    }

    private void OnSolidColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_loading)
            return;
        var c = args.NewColor;
        var hex = $"#FF{c.R:X2}{c.G:X2}{c.B:X2}";
        MutateSettings(s => s.SolidColor = hex);
        UpdateSolidColorUi(hex);
    }

    public void ShowPage(int pageIndex, string? action = null)
    {
        int idx = Math.Clamp(pageIndex, 0, Nav.MenuItems.Count - 1);
        Nav.SelectedItem = Nav.MenuItems[idx];
        if (idx == 4 && action == "import")
            DispatcherQueue.TryEnqueue(() => OnImportLyricsClick(ImportLyricsButton, new RoutedEventArgs()));
        else if (idx == 4 && action == "search")
            DispatcherQueue.TryEnqueue(() => OnSearchLyricsClick(SearchLyricsButton, new RoutedEventArgs()));
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
            return;
        UIElement[] pages = [Page0, Page1, Page2, Page3, Page4, Page5, Page6, Page7, Page8];
        for (int n = 0; n < pages.Length; n++)
            pages[n].Visibility = tag == n.ToString() ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadTools(AppSettings s)
    {
        TimerToggle.IsOn = s.TimerEnabled;
        AutoContinueToggle.IsOn = s.PomodoroAutoContinue;
        TimerSoundToggle.IsOn = s.TimerSound;
        IdleClockToggle.IsOn = s.ShowIdleClock;
        FocusBox.Value = s.PomodoroFocusMinutes;
        ShortBreakBox.Value = s.PomodoroShortBreakMinutes;
        LongBreakBox.Value = s.PomodoroLongBreakMinutes;
        RoundsBox.Value = s.PomodoroRounds;
    }

    private void OnPomodoroChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || !double.IsFinite(args.NewValue))
            return;
        int value = (int)Math.Round(args.NewValue);
        MutateSettings(s =>
        {
            if (sender == FocusBox) s.PomodoroFocusMinutes = value;
            else if (sender == ShortBreakBox) s.PomodoroShortBreakMinutes = value;
            else if (sender == LongBreakBox) s.PomodoroLongBreakMinutes = value;
            else if (sender == RoundsBox) s.PomodoroRounds = value;
        });
    }

    private void OnMotionPreferenceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && MotionBox.SelectedIndex >= 0)
            MutateSettings(s => s.Motion = (MotionPreference)MotionBox.SelectedIndex);
    }

    private void OnGamePresentationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && GamePresentationBox.SelectedIndex >= 0)
            MutateSettings(s => s.GamePresentation = (GamePresentation)GamePresentationBox.SelectedIndex);
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && SourceBox.SelectedIndex >= 0)
            MutateSettings(s => s.Source = (PlayerSource)SourceBox.SelectedIndex);
    }

    private void OnLyricPreferenceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && LyricPreferenceBox.SelectedIndex >= 0)
            MutateSettings(s => s.LyricPreference = (LyricPreference)LyricPreferenceBox.SelectedIndex);
    }

    private void OnLyricProviderChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        MutateSettings(s =>
        {
            s.EnableNeteaseLyrics = NeteaseProviderBox.IsChecked == true;
            s.EnableQqMusicLyrics = QqProviderBox.IsChecked == true;
            s.EnableLrclibLyrics = LrclibProviderBox.IsChecked == true;
            s.EnableKugouLyrics = KugouProviderBox.IsChecked == true;
        });
    }

    private void OnSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading)
            return;
        var slider = (Slider)sender;
        MutateSettings(s =>
        {
            if (slider == CollapsedWidthSlider) s.CollapsedWidth = e.NewValue;
            else if (slider == ExpandedWidthSlider) s.ExpandedWidth = e.NewValue;
            else if (slider == DimSlider) s.BackdropDim = e.NewValue / 100;
            else if (slider == CornerRadiusSlider) s.CornerRadius = e.NewValue;
            else if (slider == VolumeStepSlider) s.VolumeStep = e.NewValue / 100;
            else if (slider == ScaleSlider) s.Scale = e.NewValue / 100;
            else if (slider == HoverDelaySlider) s.HoverExpandDelayMs = (int)e.NewValue;
            else if (slider == CollapseDelaySlider) s.CollapseDelayMs = (int)e.NewValue;
            else if (slider == LyricOffsetSlider) s.LyricOffsetMs = (int)e.NewValue;
            else if (slider == LyricFontSizeSlider) s.LyricFontSize = Math.Clamp(e.NewValue, 12, 28);
            else if (slider == LyricsHeightSlider) s.LyricsPanelHeight = Math.Clamp(e.NewValue, 160, 420);
        });
        UpdateSliderLabels();
        if (slider == LyricFontSizeSlider)
            UpdateLyricPreview();
    }

    private void OnResetGlobalOffsetClick(object sender, RoutedEventArgs e)
    {
        LyricOffsetSlider.Value = 0;
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        var toggle = (ToggleSwitch)sender;
        if (toggle == StartupToggle)
        {
            StartupService.SetEnabled(StartupToggle.IsOn);
            return;
        }
        MutateSettings(s =>
        {
            if (toggle == VisualizerToggle) s.ShowVisualizer = VisualizerToggle.IsOn;
            else if (toggle == DropletToggle) s.DropletEffect = DropletToggle.IsOn;
            else if (toggle == FlowToggle) s.LyricFlowAroundCover = FlowToggle.IsOn;
            else if (toggle == SweepToggle) s.WordSweep = SweepToggle.IsOn;
            else if (toggle == PeekToggle) s.PeekOnTrackChange = PeekToggle.IsOn;
            else if (toggle == ClickLyricsToggle) s.ClickToShowLyrics = ClickLyricsToggle.IsOn;
            else if (toggle == HideIdleToggle) s.HideWhenIdle = HideIdleToggle.IsOn;
            else if (toggle == AutoUpdateToggle) s.AutoCheckUpdates = AutoUpdateToggle.IsOn;
            else if (toggle == TimerToggle) s.TimerEnabled = TimerToggle.IsOn;
            else if (toggle == AutoContinueToggle) s.PomodoroAutoContinue = AutoContinueToggle.IsOn;
            else if (toggle == TimerSoundToggle) s.TimerSound = TimerSoundToggle.IsOn;
            else if (toggle == IdleClockToggle) s.ShowIdleClock = IdleClockToggle.IsOn;
            else if (toggle == QuotaToggle) s.QuotaEnabled = QuotaToggle.IsOn;
            else if (toggle == QuotaAlertToggle) s.QuotaAlerts = QuotaAlertToggle.IsOn;
            else if (toggle == HidePanelToggle) s.IsIslandVisible = !HidePanelToggle.IsOn;
            else if (toggle == ClickThroughToggle) s.ClickThroughLocked = ClickThroughToggle.IsOn;
            else if (toggle == TopmostToggle) s.TopmostGuard = TopmostToggle.IsOn;
            else if (toggle == YieldFullscreenToggle) s.YieldToExclusiveFullscreen = YieldFullscreenToggle.IsOn;
            else if (toggle == FitLyricsToggle) s.FitCollapsedToLyrics = FitLyricsToggle.IsOn;
            else if (toggle == TwoLineToggle) s.CollapsedTwoLineLyrics = TwoLineToggle.IsOn;
            else if (toggle == CollapsedShowTranslationToggle) s.CollapsedShowTranslation = CollapsedShowTranslationToggle.IsOn;
            else if (toggle == LyricsToggle) s.LyricsEnabled = LyricsToggle.IsOn;
            else if (toggle == TranslationToggle) s.ShowTranslation = TranslationToggle.IsOn;
            else if (toggle == RomajiToggle) s.ShowRomaji = RomajiToggle.IsOn;
        });
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        StopRecording();
        MutateSettings(s => s.Hotkeys = AppSettings.DefaultHotkeys());
        UpdateHotkeyRows();
    }

    private void OnOpenDataDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(SettingsService.DataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", SettingsService.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowDataStatus("打开配置目录失败：" + ex.Message); }
    }

    private void OnOpenLyricsDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_lyrics.CacheDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", _lyrics.CacheDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowDataStatus("打开歌词目录失败：" + ex.Message); }
    }

    private async void OnExportSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"LaLaLand-settings-{DateTime.Now:yyyyMMdd}",
            };
            picker.FileTypeChoices.Add("JSON 配置文件", [".json"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null || _lyricsClosed) return;
            await File.WriteAllTextAsync(file.Path, _settings.ExportJson());
            ShowDataStatus($"已导出配置备份：{file.Name}");
        }
        catch (Exception ex) { if (!_lyricsClosed) ShowDataStatus("导出配置失败：" + ex.Message); }
    }

    private async void OnImportSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null || _lyricsClosed) return;
            var json = await File.ReadAllTextAsync(file.Path);
            if (!_settings.TryImportJson(json, out var error))
            {
                ShowDataStatus("导入配置失败：" + error);
                return;
            }
            Load();
            UpdateLyricsManagement(force: true);
            ShowDataStatus($"已导入配置：{file.Name}");
        }
        catch (Exception ex) { if (!_lyricsClosed) ShowDataStatus("导入配置失败：" + ex.Message); }
    }

    private async void OnResetAllSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "恢复全部默认设置",
                Content = "将重置外观、位置、行为、快捷键与单曲时间校准，但保留已导入的本地歌词与在线缓存。是否继续？",
                PrimaryButtonText = "确认重置",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_lyricsClosed)
            {
                _settings.ResetToDefaults();
                Load();
                UpdateLyricsManagement(force: true);
                ShowDataStatus("已恢复全部默认设置");
            }
        }
        catch (Exception ex) { if (!_lyricsClosed) ShowDataStatus("重置设置失败：" + ex.Message); }
        finally { _dialogOpen = false; }
    }

    private void ShowDataStatus(string text)
    {
        DataActionStatus.Text = text;
        DataActionStatus.Visibility = Visibility.Visible;
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        _lyrics.ClearCache();
        LyricsActionStatus.Text = "已清除在线缓存；本地歌词和单曲校准已保留";
    }

    // ---------------------------------------------------------------- hotkeys

    private void BuildHotkeyRows()
    {
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = HotkeyFormatter.ActionName(action), FontSize = 14 });
            var warning = new TextBlock
            {
                Text = "与其他程序冲突，未能注册",
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 232, 80, 80)),
                Visibility = Visibility.Collapsed,
            };
            labels.Children.Add(warning);
            grid.Children.Add(labels);

            var button = new Button { MinWidth = 180, VerticalAlignment = VerticalAlignment.Center, Tag = action };
            button.Click += (_, _) => StartRecording(action);
            button.PreviewKeyDown += OnHotkeyKeyDown;
            button.LostFocus += (_, _) => StopRecording();
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);

            var clear = new Button
            {
                Content = new FontIcon { Glyph = char.ConvertFromUtf32(0xE711), FontSize = 12 },
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(clear, "清除");
            AutomationProperties.SetName(clear, $"清除快捷键：{HotkeyFormatter.ActionName(action)}");
            clear.Click += (_, _) => MutateSettings(s => s.Hotkeys[action] = null);
            Grid.SetColumn(clear, 2);
            grid.Children.Add(clear);

            HotkeyList.Children.Add(new Border { Style = (Style)((FrameworkElement)Content).Resources["CardStyle"], Child = grid });
            _hotkeyRows[action] = (button, warning);
        }
        _settings.Changed += OnHotkeySettingsChanged;
        Closed += (_, _) => _settings.Changed -= OnHotkeySettingsChanged;
    }

    private void OnHotkeySettingsChanged(SettingsArea areas)
    {
        if (areas.HasFlag(SettingsArea.Hotkeys))
            UpdateHotkeyRows();
    }

    /// <summary>Gives every switch, slider and box the title of its row, which screen readers otherwise cannot relate to it.</summary>
    private void NameControls(UIElement? element, string? title)
    {
        switch (element)
        {
            case ScrollViewer { Content: UIElement content }:
                NameControls(content, title);
                break;
            case Border { Child: { } child }:
                NameControls(child, title);
                break;
            case Panel panel:
                var rowTitle = (Style)((FrameworkElement)Content).Resources["RowTitleStyle"];
                title = panel.Children.Concat(panel.Children.OfType<StackPanel>().SelectMany(p => p.Children))
                    .OfType<TextBlock>().FirstOrDefault(t => t.Style == rowTitle)?.Text ?? title;
                foreach (var item in panel.Children)
                    NameControls(item, title);
                break;
            case ToggleSwitch or Slider or ComboBox or TextBox or NumberBox when title is not null &&
                    string.IsNullOrEmpty(AutomationProperties.GetName(element)):
                AutomationProperties.SetName(element, element is NumberBox { Header: string header } ? $"{title}：{header}" : title);
                break;
        }
    }

    private void UpdateHotkeyRows()
    {
        foreach (var (action, (button, warning)) in _hotkeyRows)
        {
            if (_recording != action)
                button.Content = HotkeyFormatter.Format(_settings.Current.Hotkeys.GetValueOrDefault(action));
            bool conflict = _hotkeys.Conflicts.Contains(action);
            warning.Visibility = conflict ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(button, $"{HotkeyFormatter.ActionName(action)}：{button.Content}" + (conflict ? "，" + warning.Text : ""));
        }
    }

    private void StartRecording(HotkeyAction action)
    {
        StopRecording();
        _recording = action;
        _hotkeys.Suspend(); // otherwise the current combination would fire instead of being captured
        var button = _hotkeyRows[action].Button;
        button.Content = "请按下组合键…";
        AutomationProperties.SetName(button, $"{HotkeyFormatter.ActionName(action)}：请按下组合键");
    }

    private void StopRecording()
    {
        if (_recording is null)
            return;
        _recording = null;
        _hotkeys.Resume();
        UpdateHotkeyRows();
    }

    private void OnHotkeyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_recording is not { } action || ((Button)sender).Tag is not HotkeyAction owner || owner != action)
            return;
        e.Handled = true;

        var key = e.Key;
        if (key == VirtualKey.Escape)
        {
            StopRecording();
            return;
        }
        if (key is VirtualKey.Back or VirtualKey.Delete)
        {
            MutateSettings(s => s.Hotkeys[action] = null);
            StopRecording();
            return;
        }
        if (key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift or VirtualKey.LeftWindows or VirtualKey.RightWindows
            or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftShift or VirtualKey.RightShift)
            return;

        uint modifiers = 0;
        if (IsDown(VirtualKey.Control)) modifiers |= Native.MOD_CONTROL;
        if (IsDown(VirtualKey.Menu)) modifiers |= Native.MOD_ALT;
        if (IsDown(VirtualKey.Shift)) modifiers |= Native.MOD_SHIFT;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) modifiers |= Native.MOD_WIN;

        // Bare keys are only allowed for F-keys and media keys, otherwise normal typing would be hijacked.
        bool standalone = key is >= VirtualKey.F1 and <= VirtualKey.F24 || (int)key is >= 0xB0 and <= 0xB3;
        if (modifiers == 0 && !standalone)
            return;

        var binding = new HotkeyBinding(modifiers, (uint)key);
        MutateSettings(s =>
        {
            // A combination can only belong to one action.
            foreach (var other in s.Hotkeys.Where(p => p.Key != action && p.Value == binding).Select(p => p.Key).ToList())
                s.Hotkeys[other] = null;
            s.Hotkeys[action] = binding;
        });
        StopRecording();
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
