using LaLaLand.Controls;
using LaLaLand.Models;
using LaLaLand.Modules;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LaLaLand.Views;

/// <summary>
/// Hosts the small tools next to music. Pill: playing music first, then something ongoing (a timer), then a paused
/// song, then an ambient module (the clock). While music owns the pill an ongoing module is a small ring at its end.
/// Expanded: one page at a time, switched with the buttons at the top right.
/// </summary>
public sealed partial class IslandWindow
{
    private const double RingRoom = 26; // ring plus the gap before it
    private const double AlertSeconds = 8;

    private readonly Dictionary<IIslandModule, ModuleCard> _cards = [];
    private IReadOnlyList<IIslandModule> _modules = [];
    private IIslandModule? _pillModule; // null = music
    private IIslandModule? _page;       // null = music
    private DispatcherQueueTimer _moduleTimer = null!;
    private DispatcherQueueTimer _alertTimer = null!;
    private bool _alerting;

    private bool RingVisible => MiniRing.Visibility == Visibility.Visible;

    private void InitModules()
    {
        _modules = App.Modules;
        _moduleTimer = CreateTimer(RefreshModules);
        _alertTimer = CreateTimer(EndAlert);
        foreach (var module in _modules)
        {
            module.Changed += OnModuleChanged;
            if (module.CreateCard() is not { } card)
                continue;
            card.Visibility = Visibility.Collapsed;
            _cards[module] = card;
            ModuleHost.Children.Add(card);
        }
    }

    private void ShutdownModules()
    {
        foreach (var module in _modules)
            module.Changed -= OnModuleChanged;
    }

    private void OnModuleChanged()
    {
        if (!_allowClose)
            RefreshModules();
    }

    private IIslandModule? ResolvePill()
    {
        bool hasMusic = _media.Track is not null || _media.IsWorkerFaulted;
        if (hasMusic && _media.IsPlaying)
            return null;
        return _modules.FirstOrDefault(m => m.Presence == ModulePresence.Ongoing)
            ?? (hasMusic ? null : _modules.FirstOrDefault(m => m.Presence == ModulePresence.Ambient));
    }

    /// <summary>Re-evaluates who owns the pill and updates everything a module shows.</summary>
    private void RefreshModules()
    {
        double maxWidth = CollapsedMaxWidth;
        var pill = ResolvePill();
        var ring = pill is null ? _modules.FirstOrDefault(m => m.ShowRing && m.Progress is not null) : null;
        bool changed = pill != _pillModule || ring is not null != RingVisible;
        _pillModule = pill;
        MiniRing.Visibility = ring is null ? Visibility.Collapsed : Visibility.Visible;
        if (ring is not null)
            MiniRing.Value = ring.Progress!.Value;

        if (changed)
        {
            if (Math.Abs(CollapsedMaxWidth - maxWidth) > 0.5)
                ApplyLayout();
            ApplyCollapsedStyle();
            UpdateRegion(_state);
        }
        else if (_pillModule is not null && _state == IslandState.Collapsed)
        {
            UpdateTicker(animate: false);
        }
        if (_page is { } page && _state != IslandState.Collapsed)
            _cards[page].Refresh();
        UpdateVisibility();
        ScheduleModules();
    }

    /// <summary>Wakes up when a visible text changes next; nothing runs while the island is hidden.</summary>
    private void ScheduleModules()
    {
        _moduleTimer.Stop();
        if (!_isShown)
            return;
        var next = _modules.Where(m => m == _pillModule || m == _page || m.Presence == ModulePresence.Ongoing)
            .Select(m => m.NextRefresh).Where(t => t is not null).Min();
        if (next is not { } wait)
            return;
        _moduleTimer.Interval = wait < TimeSpan.FromMilliseconds(20) ? TimeSpan.FromMilliseconds(20) : wait;
        _moduleTimer.Start();
    }

    // ---------------------------------------------------------------- pages

    private bool HasPage(IIslandModule? module) => module is { Enabled: true } && _cards.ContainsKey(module);

    /// <summary>What to open when the pointer reaches the pill: the page of whatever it is showing.</summary>
    private IIslandModule? DefaultPage() =>
        HasPage(_pillModule) ? _pillModule
        : _media.Track is not null || _media.IsWorkerFaulted ? null
        : _modules.FirstOrDefault(HasPage);

    private void ShowPage(IIslandModule? module)
    {
        _page = HasPage(module) ? module : null;
        NowPlayingCard.Visibility = _page is null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (owner, card) in _cards)
            card.Visibility = owner == _page ? Visibility.Visible : Visibility.Collapsed;
        if (_page is not { } page)
            return;
        _cards[page].SetNotice(_notice);
        page.OnOpened();
        if (_state == IslandState.Full)
            GoTo(IslandState.Expanded); // lyrics belong to the music page
        ScheduleModules();
    }

    private void ApplyModuleSettings()
    {
        var enabled = _modules.Where(HasPage).ToArray();
        FillTabs(ModuleTabs, enabled);
        foreach (var (owner, card) in _cards)
            FillTabs(card.Tabs, [null, .. enabled.Where(m => m != owner)]);
        ApplyModuleTheme(IsLightContent);
        if (_page is not null && !HasPage(_page))
            ShowPage(null);
        RefreshModules();
    }

    /// <param name="targets">Null stands for the music page.</param>
    private void FillTabs(StackPanel panel, IEnumerable<IIslandModule?> targets)
    {
        panel.Children.Clear();
        foreach (var target in targets)
        {
            var button = new Button
            {
                Content = new FontIcon
                {
                    FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                    FontSize = 14,
                    Glyph = target?.Glyph ?? char.ConvertFromUtf32(0xE8D6),
                },
            };
            Describe(button, target?.Title ?? "正在播放");
            button.Click += (_, _) => ShowPage(target);
            panel.Children.Add(button);
        }
    }

    private void ApplyModuleTheme(bool light)
    {
        var style = (Style)Application.Current.Resources[light ? "IslandIconButtonLightStyle" : "IslandIconButtonStyle"];
        foreach (var button in _cards.Values.Select(c => c.Tabs).Append(ModuleTabs).SelectMany(p => p.Children).OfType<Button>())
            button.Style = style;
        foreach (var card in _cards.Values)
            card.SetTheme(light, _accentBrush);
        MiniRing.SetBrushes(new SolidColorBrush(light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x2E, 255, 255, 255)), _accentBrush);
    }

    // ---------------------------------------------------------------- alerts

    /// <summary>Something finished: open the module's page for a few seconds without interrupting what the user is doing.</summary>
    /// <param name="open">False only shows the message, without opening the page.</param>
    public void Alert(IIslandModule module, string text, bool open = true)
    {
        if (_allowClose)
            return;
        // Keeps the island on screen even if the finished timer was the only reason for it to be there.
        _alerting = true;
        _alertTimer.Interval = TimeSpan.FromSeconds(AlertSeconds);
        _alertTimer.Start();
        RevealInGame();
        UpdateVisibility();
        ShowNotice(text); // falls back to a Windows notification when the island cannot be shown
        if (!open || !_isShown || _state != IslandState.Collapsed)
            return;
        GoTo(IslandState.Expanded);
        ShowPage(module);
        if (!_pointerInside)
        {
            _collapseTimer.Interval = TimeSpan.FromSeconds(AlertSeconds);
            _collapseTimer.Start();
        }
    }

    private void EndAlert()
    {
        if (_pointerInside)
        {
            _alertTimer.Interval = TimeSpan.FromSeconds(2);
            _alertTimer.Start();
            return;
        }
        _alerting = false;
        UpdateVisibility();
    }
}
