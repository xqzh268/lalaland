using LaLaLand.Controls;
using LaLaLand.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LaLaLand.Modules;

/// <summary>Ring with the remaining time on the left, the controls that make sense right now on the right.</summary>
public sealed partial class TimerCard : ModuleCard
{
    private static readonly int[] Presets = [5, 10, 25, 45];

    private readonly TimerService _timer;
    private readonly TextBlock _heading = new() { FontSize = 13, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly RingGauge _ring = new() { Width = 112, Height = 112, Thickness = 6 };
    private readonly TextBlock _time = new() { FontSize = 24, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _idle = new() { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _active = new() { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Button> _buttons = [];
    private readonly Button _toggle, _skip;
    private int _minutes = 15;
    private string? _notice;

    public TimerCard(TimerService timer)
    {
        _timer = timer;
        Padding = new Thickness(18, 16, 14, 12);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(_heading);
        SetColumn(Tabs, 1);
        header.Children.Add(Tabs);
        Children.Add(header);

        var body = new Grid { ColumnSpacing = 20 };
        SetRow(body, 1);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dial = new Grid { VerticalAlignment = VerticalAlignment.Center };
        dial.Children.Add(_ring);
        dial.Children.Add(_time);
        body.Children.Add(dial);
        SetColumn(_idle, 1);
        SetColumn(_active, 1);
        body.Children.Add(_idle);
        body.Children.Add(_active);
        Children.Add(body);

        _idle.Children.Add(Row(Presets.Select(m => Chip($"{m}分", $"倒计时 {m} 分钟", () => timer.StartCountdown(m))).ToArray()));
        _idle.Children.Add(Row(
            Chip("−1", "减少 1 分钟", () => SetMinutes(_minutes - 1)),
            Chip("+1", "增加 1 分钟", () => SetMinutes(_minutes + 1)),
            Chip("开始", "按所选时间开始倒计时", () => timer.StartCountdown(_minutes), 84)));
        _idle.Children.Add(Row(Chip("开始番茄钟", "开始番茄钟", timer.StartPomodoro, 172)));

        _toggle = Chip("暂停", "暂停", timer.Toggle, 84);
        _skip = Chip("跳过当前阶段", "跳过当前阶段", timer.Skip, 172);
        _active.Children.Add(Row(_toggle, Chip("停止", "停止计时", timer.Stop, 84)));
        _active.Children.Add(Row(Chip("+1 分", "延长 1 分钟", () => timer.Add(1), 84), Chip("+5 分", "延长 5 分钟", () => timer.Add(5), 84)));
        _active.Children.Add(Row(_skip));
        Refresh();
    }

    public override void Refresh()
    {
        var e = _timer.Engine;
        var plan = _timer.Plan;
        _heading.Text = _notice ?? (!e.IsActive ? $"计时器 · 番茄钟 {plan.FocusMinutes} / {plan.ShortBreakMinutes} 分钟"
            : !e.IsPomodoro ? e.IsRunning ? "倒计时" : "倒计时 · 已暂停"
            : $"{TimerEngine.Name(e.State.Phase)} · 已完成 {e.State.CompletedFocus} / {plan.Rounds}" + (e.IsWaiting ? " · 待开始" : e.IsRunning ? "" : " · 已暂停"));
        var shown = e.IsActive ? e.Remaining : TimeSpan.FromMinutes(_minutes);
        _time.Text = TimerEngine.Format(shown);
        _time.FontSize = shown.TotalHours >= 1 ? 20 : 24;
        _ring.Value = e.IsActive ? e.Fraction : 1;
        _idle.Visibility = e.IsActive ? Visibility.Collapsed : Visibility.Visible;
        _active.Visibility = e.IsActive ? Visibility.Visible : Visibility.Collapsed;
        _skip.Visibility = e.IsPomodoro ? Visibility.Visible : Visibility.Collapsed;
        string action = e.IsRunning ? "暂停" : e.IsWaiting ? "开始" : "继续";
        if (AutomationProperties.GetName(_toggle) != action)
        {
            ((TextBlock)_toggle.Content).Text = action;
            AutomationProperties.SetName(_toggle, action);
        }
    }

    public override void SetNotice(string? text)
    {
        _notice = text;
        Refresh();
    }

    public override void SetTheme(bool light, Brush accent)
    {
        var ink = new SolidColorBrush(light ? Color.FromArgb(255, 24, 24, 28) : Microsoft.UI.Colors.White);
        var fill = new SolidColorBrush(light ? Color.FromArgb(0x12, 0, 0, 0) : Color.FromArgb(0x1C, 255, 255, 255));
        _heading.Foreground = _time.Foreground = ink;
        _ring.SetBrushes(new SolidColorBrush(light ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x26, 255, 255, 255)), accent);
        var style = (Style)Application.Current.Resources[light ? "IslandIconButtonLightStyle" : "IslandIconButtonStyle"];
        foreach (var button in _buttons)
        {
            button.Style = style;
            button.Background = fill;
        }
    }

    private void SetMinutes(int minutes)
    {
        _minutes = Math.Clamp(minutes, 1, 24 * 60);
        Refresh();
    }

    private static StackPanel Row(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    private Button Chip(string text, string name, Action click, double width = 40)
    {
        var button = new Button
        {
            Width = width,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Content = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold },
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        _buttons.Add(button);
        return button;
    }
}
