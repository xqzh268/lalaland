using LaLaLand.Controls;
using LaLaLand.Services;
using LaLaLand.Services.Quota;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LaLaLand.Modules;

/// <summary>
/// Subscriptions as tiles with two rings (outer: 5 hours, inner: week), below them a list of everything else: name and
/// what is left, a thin bar for the tightest allowance, details.
/// </summary>
public sealed partial class QuotaCard : ModuleCard
{
    private static readonly Color Low = Color.FromArgb(255, 255, 176, 32), Critical = Color.FromArgb(255, 255, 84, 84);

    private readonly QuotaService _quota;
    private readonly TextBlock _heading = new() { FontSize = 13, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _rows = new() { Spacing = 9, Margin = new Thickness(0, 4, 10, 4) };
    private readonly Button _refresh;
    private string? _notice;
    private Brush _ink = new SolidColorBrush(Microsoft.UI.Colors.White), _track = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)), _accent = new SolidColorBrush(Microsoft.UI.Colors.White);

    public QuotaCard(QuotaService quota)
    {
        _quota = quota;
        Padding = new Thickness(18, 16, 14, 10);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(_heading);
        _refresh = new Button { Content = new FontIcon { FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 13, Glyph = char.ConvertFromUtf32(0xE72C) } };
        ToolTipService.SetToolTip(_refresh, "刷新额度");
        AutomationProperties.SetName(_refresh, "刷新额度");
        _refresh.Click += (_, _) => _ = quota.RefreshAsync(TimeSpan.FromSeconds(10));
        SetColumn(_refresh, 1);
        header.Children.Add(_refresh);
        SetColumn(Tabs, 2);
        header.Children.Add(Tabs);
        Children.Add(header);
        var scroller = new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };
        SetRow(scroller, 1);
        Children.Add(scroller);
        Refresh();
    }

    public override void Refresh()
    {
        var newest = _quota.Accounts.Select(a => _quota.State(a).UpdatedAt).Max();
        _heading.Text = _notice ?? (_quota.IsBusy ? "额度 · 正在更新…" : newest is { } at ? $"额度 · 更新于 {at.ToLocalTime():H:mm}" : "额度");
        _refresh.IsEnabled = _quota.Accounts.Count > 0;
        _rows.Children.Clear();
        if (_quota.Accounts.Count == 0)
            _rows.Children.Add(new TextBlock { Text = "还没有添加服务，请到 设置 → 额度 中添加或从 CC Switch 导入", FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = _ink, Opacity = 0.75 });
        var tiles = _quota.Accounts.Where(a => QuotaProviders.Info(a.Kind).IsSubscription).SelectMany(a => Tiles(a, _quota.State(a))).ToList();
        for (int i = 0; i < tiles.Count; i += TilesPerRow)
        {
            var line = new Grid { ColumnSpacing = 6 };
            var part = tiles.Skip(i).Take(TilesPerRow).ToList();
            // A lone row of one or two is spread out; later rows keep the columns of the first.
            for (int c = 0; c < (tiles.Count > TilesPerRow ? TilesPerRow : part.Count); c++)
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int c = 0; c < part.Count; c++)
            {
                SetColumn(part[c], c);
                line.Children.Add(part[c]);
            }
            _rows.Children.Add(line);
        }
        foreach (var account in _quota.Accounts.Where(a => !QuotaProviders.Info(a.Kind).IsSubscription))
            _rows.Children.Add(Row(account, _quota.State(account)));
    }

    public override void SetNotice(string? text)
    {
        _notice = text;
        Refresh();
    }

    public override void SetTheme(bool light, Brush accent)
    {
        _ink = new SolidColorBrush(light ? Color.FromArgb(255, 24, 24, 28) : Microsoft.UI.Colors.White);
        _track = new SolidColorBrush(light ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x26, 255, 255, 255));
        _accent = accent;
        _heading.Foreground = _ink;
        _refresh.Style = (Style)Application.Current.Resources[light ? "IslandIconButtonLightStyle" : "IslandIconButtonStyle"];
        Refresh();
    }

    /// <summary>The figure at the end of a row: money if there is any, otherwise the share left.</summary>
    internal static string Headline(QuotaState state) => state.Reading switch
    {
        null => state.Loading ? "…" : "—",
        { Balance: { } balance } r => QuotaText.Money(balance, r.Unit),
        { Tightest: { } meter } => "剩余 " + QuotaText.Percent(meter.Left),
        _ => "",
    };

    internal static string Details(QuotaState state, DateTimeOffset now)
    {
        if (state.Error is { } error)
            return state.Reading is null ? error : $"{error}（显示的是上次结果）";
        if (state.Reading is not { } r)
            return state.Loading ? "正在查询" : "等待查询";
        var parts = r.Meters.Select(m => $"{m.FullLabel} {QuotaText.Percent(m.Left)}").ToList();
        if (r.Tightest?.ResetsAt is { } reset) parts.Add(QuotaText.Until(reset, now));
        if (r.Note.Length > 0) parts.Add(r.Note);
        if (parts.Count == 0) parts.Add(r.Plan.Length > 0 ? r.Plan : "账户余额");
        return string.Join(" · ", parts);
    }

    private const int TilesPerRow = 3;

    /// <summary>One tile per model family; families other than the first only appear once they have been used.</summary>
    private IEnumerable<StackPanel> Tiles(QuotaAccount account, QuotaState state)
    {
        var groups = state.Reading?.Meters.GroupBy(m => m.Group).ToList() ?? [];
        if (groups.Count == 0)
        {
            yield return Tile(account.Name, [], state);
            yield break;
        }
        foreach (var group in groups.Where((g, i) => i == 0 || g.Any(m => m.Used > 0.001)))
            yield return Tile(group == groups[0] ? account.Name : group.Key, [.. group], state);
    }

    private StackPanel Tile(string name, QuotaMeter[] meters, QuotaState state)
    {
        var now = DateTimeOffset.UtcNow;
        var tile = new StackPanel { Spacing = 1, HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var dial = new Grid { Width = 66, Height = 66, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 3) };
        for (int i = 0; i < 2; i++)
        {
            double size = i == 0 ? 66 : 48;
            var ring = new RingGauge { Width = size, Height = size, Thickness = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            ring.SetBrushes(_track, i < meters.Length ? LevelBrush(meters[i].Left) : _track);
            ring.Value = i < meters.Length ? meters[i].Left : 0;
            dial.Children.Add(ring);
        }
        string figure = meters.Length > 0 ? QuotaText.Percent(meters.Min(m => m.Left)) : state.Loading ? "…" : "—";
        dial.Children.Add(new TextBlock { Text = figure, FontSize = figure.Length > 3 ? 10 : 11.5, FontWeight = FontWeights.SemiBold, Foreground = _ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        tile.Children.Add(dial);

        TextBlock Line(string text, double size, double opacity) => new()
        {
            Text = text, FontSize = size, Opacity = opacity, Foreground = _ink, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
        };
        var title = Line(name, 12.5, 1);
        title.FontWeight = FontWeights.SemiBold;
        tile.Children.Add(title);
        foreach (var meter in meters)
        {
            string label = meter.Label switch { "5 小时" => "5h", "每周" => "周", _ => meter.Label };
            string reset = meter.ResetsAt is { } at && at > now ? " · " + QuotaText.Short(at - now) : "";
            tile.Children.Add(Line($"{label} {QuotaText.Percent(meter.Left)}{reset}", 10.5, 0.65));
        }
        string details = meters.Length == 0 ? Details(state, now)
            : string.Join("\n", meters.Select(m => $"{m.FullLabel}：剩余 {QuotaText.Percent(m.Left)}" + (m.ResetsAt is { } at ? "，" + QuotaText.Until(at, now) : "")).Append(state.Error ?? state.Reading?.Note ?? "").Where(t => t.Length > 0));
        if (meters.Length == 0)
        {
            var reason = Line(details, 10.5, 0.65);
            reason.TextWrapping = TextWrapping.Wrap;
            reason.MaxLines = 2;
            reason.MaxWidth = 116;
            tile.Children.Add(reason);
        }
        ToolTipService.SetToolTip(tile, details);
        AutomationProperties.SetName(tile, $"{name}，{details.Replace("\n", "，")}");
        return tile;
    }

    private Brush LevelBrush(double left) =>
        left <= QuotaAlerts.Critical ? new SolidColorBrush(Critical) : left <= 0.2 ? new SolidColorBrush(Low) : _accent;

    private Grid Row(QuotaAccount account, QuotaState state)
    {
        var row = new Grid { RowSpacing = 3, ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 3; i++) row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        row.Children.Add(new TextBlock { Text = account.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _ink, TextTrimming = TextTrimming.CharacterEllipsis });
        var tightest = state.Reading?.Tightest;
        var figure = new TextBlock { Text = Headline(state), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = _ink };
        SetColumn(figure, 1);
        row.Children.Add(figure);
        if (tightest is not null)
        {
            // Star columns instead of a fixed width: the bar follows the card.
            var bar = new Grid { Height = 3, CornerRadius = new CornerRadius(1.5), Background = _track };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(tightest.Left, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - tightest.Left, GridUnitType.Star) });
            bar.Children.Add(new Border { Background = LevelBrush(tightest.Left), CornerRadius = new CornerRadius(1.5) });
            SetRow(bar, 1);
            SetColumnSpan(bar, 2);
            row.Children.Add(bar);
        }
        var details = new TextBlock { Text = Details(state, DateTimeOffset.UtcNow), FontSize = 11, Foreground = _ink, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(details, details.Text);
        SetRow(details, 2);
        SetColumnSpan(details, 2);
        row.Children.Add(details);
        return row;
    }
}
