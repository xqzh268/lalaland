using LaLaLand.Models;
using LaLaLand.Modules;
using LaLaLand.Services;
using LaLaLand.Services.Quota;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LaLaLand.Views;

public sealed partial class SettingsWindow
{
    private void InitQuota()
    {
        App.Quota.Changed += RefreshQuotaList;
        Closed += (_, _) => App.Quota.Changed -= RefreshQuotaList;
        RefreshQuotaList();
    }

    private void LoadQuota(AppSettings s)
    {
        QuotaToggle.IsOn = s.QuotaEnabled;
        QuotaAlertToggle.IsOn = s.QuotaAlerts;
        QuotaAlertBox.Value = s.QuotaAlertPercent;
        QuotaIntervalBox.Value = s.QuotaRefreshMinutes;
    }

    private void OnQuotaNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || !double.IsFinite(args.NewValue))
            return;
        int value = (int)Math.Round(args.NewValue);
        MutateSettings(s => { if (sender == QuotaAlertBox) s.QuotaAlertPercent = value; else s.QuotaRefreshMinutes = value; });
    }

    private void OnQuotaRingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && QuotaRingBox.SelectedItem is ComboBoxItem { Tag: string id })
            MutateSettings(s => s.QuotaRingAccount = id);
    }

    private void RefreshQuotaList()
    {
        if (_lyricsClosed)
            return;
        var accounts = App.Quota.Accounts;
        QuotaList.Children.Clear();
        foreach (var account in accounts)
            QuotaList.Children.Add(QuotaRow(account, first: account == accounts[0]));
        QuotaEmptyText.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool loading = _loading;
        _loading = true;
        string[] shown = ["", .. accounts.Select(a => a.Id)];
        QuotaRingBox.Items.Clear();
        QuotaRingBox.Items.Add(new ComboBoxItem { Content = "不显示", Tag = "" });
        foreach (var account in accounts)
            QuotaRingBox.Items.Add(new ComboBoxItem { Content = account.Name, Tag = account.Id });
        QuotaRingBox.SelectedIndex = Math.Max(0, Array.IndexOf(shown, _settings.Current.QuotaRingAccount));
        _loading = loading;
    }

    private Border QuotaRow(QuotaAccount account, bool first)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var resources = ((FrameworkElement)Content).Resources;
        var state = App.Quota.State(account);
        string headline = QuotaCard.Headline(state);
        Uri.TryCreate(account.BaseUrl, UriKind.Absolute, out var uri);
        string host = QuotaProviders.Info(account.Kind).IsSubscription ? "本机" : uri?.Host ?? account.BaseUrl;
        string plainHttp = uri is { Scheme: "http", IsLoopback: false } ? " · 未加密连接" : "";
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = headline.Length > 1 ? $"{account.Name}　{headline}" : account.Name, Style = (Style)resources["RowTitleStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        labels.Children.Add(new TextBlock
        {
            Text = $"{QuotaProviders.Info(account.Kind).Name} · {host}{plainHttp}\n{(_settings.Current.QuotaEnabled ? QuotaCard.Details(state, DateTimeOffset.UtcNow) : "未开启查询")}",
            Style = (Style)resources["RowDescStyle"],
        });
        grid.Children.Add(labels);
        void Add(string glyph, string name, Action click, bool enabled = true)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center, IsEnabled = enabled };
            ToolTipService.SetToolTip(button, name);
            AutomationProperties.SetName(button, $"{name}：{account.Name}");
            button.Click += (_, _) => click();
            Grid.SetColumn(button, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(button);
        }
        Add(char.ConvertFromUtf32(0xE70E), "上移", () => App.Quota.MoveUp(account), !first);
        Add(char.ConvertFromUtf32(0xE70F), "编辑", () => _ = EditQuotaAsync(account));
        Add(char.ConvertFromUtf32(0xE74D), "删除", () => _ = RemoveQuotaAsync(account));
        return new Border { Style = (Style)resources["CardStyle"], Child = grid };
    }

    private void OnAddQuotaClick(object sender, RoutedEventArgs e) => _ = EditQuotaAsync(null);

    private async Task EditQuotaAsync(QuotaAccount? existing)
    {
        var kind = new ComboBox { Header = "服务类型", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var info in QuotaProviders.Kinds)
            kind.Items.Add(new ComboBoxItem { Content = info.Name, Tag = info });
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, FontSize = 12 };
        var name = new TextBox { Header = "名称", Text = existing?.Name ?? "" };
        var url = new TextBox { Header = "地址", PlaceholderText = "https://", Text = existing?.BaseUrl ?? "" };
        var key = new PasswordBox { Header = "API Key", PlaceholderText = existing is null ? "" : "留空则保持不变" };
        var path = new TextBox { Header = "接口路径", PlaceholderText = "/api/usage", Text = existing?.Path ?? "" };
        var remaining = new TextBox { Header = "剩余字段", PlaceholderText = "data.balance", Text = existing?.RemainingField ?? "" };
        var used = new TextBox { Header = "已用字段（可选）", Text = existing?.UsedField ?? "" };
        var limit = new TextBox { Header = "总额字段（可选）", Text = existing?.LimitField ?? "" };
        var unit = new TextBox { Header = "单位", PlaceholderText = "USD / CNY / 点数", Text = existing?.Unit ?? "" };
        var custom = new StackPanel { Spacing = 10 };
        foreach (var box in new[] { path, remaining, used, limit, unit }) custom.Children.Add(box);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 232, 80, 80)), Visibility = Visibility.Collapsed };
        var form = new StackPanel { Spacing = 10, Width = 380 };
        foreach (var item in new UIElement[] { kind, hint, name, url, key, custom, error }) form.Children.Add(item);

        QuotaKindInfo Selected() => (QuotaKindInfo)((ComboBoxItem)kind.SelectedItem).Tag;
        string suggestedName = "", suggestedUrl = "";
        kind.SelectionChanged += (_, _) =>
        {
            var info = Selected();
            hint.Text = info.Hint;
            // Only replace what was filled in automatically.
            if (name.Text == suggestedName) name.Text = suggestedName = info.Kind switch
            {
                QuotaKind.Relay or QuotaKind.Custom => "",
                QuotaKind.Codex => "Codex",
                QuotaKind.Claude => "Claude",
                QuotaKind.Antigravity => "Gemini",
                _ => info.Name,
            };
            if (url.Text == suggestedUrl) url.Text = suggestedUrl = info.DefaultUrl;
            url.Visibility = key.Visibility = info.IsSubscription ? Visibility.Collapsed : Visibility.Visible;
            custom.Visibility = info.Kind == QuotaKind.Custom ? Visibility.Visible : Visibility.Collapsed;
        };
        kind.SelectedIndex = existing is null ? 0 : QuotaProviders.Kinds.ToList().FindIndex(k => k.Kind == existing.Kind);

        var dialog = new ContentDialog
        {
            Title = existing is null ? "添加服务" : "编辑服务",
            Content = new ScrollViewer { Content = form, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        QuotaAccount? result = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                var info = Selected();
                string root = info.IsSubscription ? "" : QuotaClient.Root(url.Text);
                bool sameHost = existing is not null && existing.BaseUrl == root;
                // A stored key must not be sent to a different address without the user entering it again.
                if (info.NeedsKey && info.Kind != QuotaKind.Custom && key.Password.Length == 0 && !(sameHost && existing!.ProtectedKey.Length > 0))
                    throw new QuotaException(existing is null ? "请填写 API Key" : "地址已更改，请重新填写 API Key");
                if (info.Kind == QuotaKind.Custom && (path.Text.Trim().Length == 0 || remaining.Text.Trim().Length + used.Text.Trim().Length == 0))
                    throw new QuotaException("请填写接口路径，以及剩余或已用字段");
                result = new QuotaAccount
                {
                    Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                    Kind = info.Kind,
                    Name = name.Text.Trim() is { Length: > 0 } text ? text : info.IsSubscription ? info.Kind.ToString() : new Uri(root).Host,
                    BaseUrl = root,
                    ProtectedKey = sameHost ? existing!.ProtectedKey : "",
                    Path = path.Text.Trim(),
                    RemainingField = remaining.Text.Trim(),
                    UsedField = used.Text.Trim(),
                    LimitField = limit.Text.Trim(),
                    Unit = unit.Text.Trim(),
                };
            }
            catch (QuotaException ex)
            {
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };
        if (await ShowDialogAsync(dialog) && result is not null)
        {
            if (result.Kind == QuotaKind.Claude && !await ConnectClaudeAsync())
                return;
            EnableQuota();
            App.Quota.Save(result, key.Password.Length > 0 ? key.Password : null);
        }
    }

    private async Task RemoveQuotaAsync(QuotaAccount account)
    {
        var dialog = new ContentDialog
        {
            Title = $"删除“{account.Name}”",
            Content = "将同时删除保存在本机的密钥，不影响服务本身。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (!await ShowDialogAsync(dialog))
            return;
        if (_settings.Current.QuotaRingAccount == account.Id)
            MutateSettings(s => s.QuotaRingAccount = "");
        App.Quota.Remove(account);
        if (account.Kind == QuotaKind.Claude && App.Quota.Accounts.All(a => a.Kind != QuotaKind.Claude))
        {
            try
            {
                QuotaStatusText.Text = App.Quota.Claude.Uninstall() ? "已移除 Claude Code 状态栏设置"
                    : "Claude Code 的状态栏设置已被改动，请手动删除 settings.json 中的 statusLine";
            }
            catch (Exception ex)
            {
                Log.Error("Removing the Claude Code status line failed", ex);
                QuotaStatusText.Text = "未能移除 Claude Code 状态栏设置";
            }
        }
    }

    /// <summary>Asks before touching the settings of Claude Code.</summary>
    private async Task<bool> ConnectClaudeAsync()
    {
        var claude = App.Quota.Claude;
        if (claude.IsInstalled)
            return true;
        var dialog = new ContentDialog
        {
            Title = "连接 Claude Code",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"将在以下文件中加入一项状态栏设置（statusLine），其他内容不变，并先备份原文件：\n{claude.SettingsPath}\n\n" +
                    "之后 Claude Code 底部会显示剩余额度，LaLaLand 只保存其中的百分比和重置时间。需要用 Claude 订阅账号登录 Claude Code，" +
                    "并在使用时更新；通过中转站或 API Key 使用时没有这项数据。删除此服务会一并移除该设置。",
            },
            PrimaryButtonText = "同意并连接",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (!await ShowDialogAsync(dialog))
            return false;
        try
        {
            claude.Install();
            QuotaStatusText.Text = "已连接 Claude Code，下次使用时更新额度";
            return true;
        }
        catch (Exception ex)
        {
            if (ex is not QuotaException) Log.Error("Connecting Claude Code failed", ex);
            QuotaStatusText.Text = ex is QuotaException ? ex.Message : "修改 Claude Code 配置失败";
            return false;
        }
    }

    private async void OnImportQuotaClick(object sender, RoutedEventArgs e)
    {
        List<CcSwitchEntry> entries;
        QuotaStatusText.Text = "";
        try
        {
            if (!File.Exists(CcSwitchImport.DatabasePath))
            {
                QuotaStatusText.Text = "没有找到 CC Switch 的配置";
                return;
            }
            entries = await Task.Run(() => CcSwitchImport.Load(CcSwitchImport.DatabasePath));
        }
        catch (Exception ex)
        {
            Log.Error("Reading CC Switch failed: " + ex.GetType().Name);
            if (!_lyricsClosed) QuotaStatusText.Text = "无法读取 CC Switch 的配置，请确认版本或稍后重试";
            return;
        }
        if (_lyricsClosed)
            return;
        var fresh = entries.Where(entry => !App.Quota.Has(entry)).ToList();
        if (fresh.Count == 0)
        {
            QuotaStatusText.Text = entries.Count == 0 ? "CC Switch 中没有带地址和密钥的服务" : "CC Switch 中的服务都已添加";
            return;
        }
        var list = new StackPanel { Spacing = 4 };
        list.Children.Add(new TextBlock { Text = "勾选要查询额度的服务。它们的密钥会用 Windows 加密后保存在本机，查询时只发送给各自的地址。", TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 8) });
        var boxes = fresh.Select(entry => new CheckBox { Content = $"{entry.Name}（{new Uri(entry.BaseUrl).Host}）", IsChecked = false }).ToList();
        foreach (var box in boxes) list.Children.Add(box);
        var dialog = new ContentDialog
        {
            Title = "从 CC Switch 导入",
            Content = new ScrollViewer { Content = list, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "导入所选",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (!await ShowDialogAsync(dialog))
            return;
        var chosen = fresh.Where((_, i) => boxes[i].IsChecked == true).ToList();
        if (chosen.Count > 0)
            EnableQuota();
        foreach (var entry in chosen)
            App.Quota.Save(new QuotaAccount { Kind = entry.Kind, Name = entry.Name, BaseUrl = entry.BaseUrl }, entry.Key);
        QuotaStatusText.Text = chosen.Count > 0 ? $"已导入 {chosen.Count} 个服务" : "";
    }

    private void OnRefreshQuotaClick(object sender, RoutedEventArgs e) => _ = App.Quota.RefreshAsync(TimeSpan.FromSeconds(10));

    private void EnableQuota()
    {
        if (!_settings.Current.QuotaEnabled)
            QuotaToggle.IsOn = true; // goes through the normal toggle handler
    }

    /// <returns>True when the primary button was chosen and the window is still open.</returns>
    private async Task<bool> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen)
            return false;
        _dialogOpen = true;
        try
        {
            dialog.XamlRoot = Content.XamlRoot;
            return await dialog.ShowAsync() == ContentDialogResult.Primary && !_lyricsClosed;
        }
        catch (Exception ex)
        {
            Log.Error("Showing a dialog failed", ex);
            return false;
        }
        finally { _dialogOpen = false; }
    }
}
