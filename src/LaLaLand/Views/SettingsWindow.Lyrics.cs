using LaLaLand.Models;
using LaLaLand.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace LaLaLand.Views;

public sealed partial class SettingsWindow
{
    private string? _lyricTrackKey;
    private bool _lyricsClosed;
    private readonly CancellationTokenSource _importCancellation = new();

    private TrackInfo? LyricTrack => App.Media.Track is { } track && App.Media.Duration > TimeSpan.Zero
        ? track with { Duration = App.Media.Duration } : App.Media.Track;

    private void InitLyricsManagement()
    {
        App.Media.TrackChanged += UpdateLyricsManagement;
        App.Media.TimelineChanged += UpdateLyricsManagement;
        _lyrics.Changed += OnLyricsManagementChanged;
        UpdateLyricsManagement();
        Closed += (_, _) =>
        {
            _lyricsClosed = true;
            _importCancellation.Cancel();
            App.Media.TrackChanged -= UpdateLyricsManagement;
            App.Media.TimelineChanged -= UpdateLyricsManagement;
            _lyrics.Changed -= OnLyricsManagementChanged;
        };
    }

    private void OnLyricsManagementChanged(TrackInfo? _) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_lyricsClosed) UpdateLyricsManagement(force: true);
    });

    private void UpdateLyricsManagement() => UpdateLyricsManagement(force: false);

    private void UpdateLyricsManagement(bool force)
    {
        if (_lyricsClosed) return;
        var track = LyricTrack;
        var key = track is null ? null : LyricCalibration.Key(track);
        if (!force && key == _lyricTrackKey && LyricTrackText.Text != "开始播放歌曲后可校准") return;
        _lyricTrackKey = key;
        bool loading = _loading;
        _loading = true;
        var calibration = key is null ? LyricCalibration.Default
            : _settings.Current.SongLyricCalibrations.GetValueOrDefault(key) ?? LyricCalibration.Default;
        SongOffsetBox.Value = calibration.SafeOffsetMs;
        SongDriftBox.Value = Math.Round((calibration.SafeScale - 1) * 100, 3);
        SongOffsetBox.IsEnabled = SongDriftBox.IsEnabled = ResetCalibrationButton.IsEnabled =
            ImportLyricsButton.IsEnabled = SearchLyricsButton.IsEnabled = track is not null;
        bool local = track is not null && _lyrics.HasLocalLyrics(track);
        RefreshLyricsButton.IsEnabled = track is not null && !local;
        RemoveLocalLyricsButton.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        LyricTrackText.Text = track is null ? "显示面板并开始播放歌曲后，可校准当前歌曲"
            : $"{track.Title} · {track.Artist} · {track.Album}（{track.Duration:m\\:ss}）";
        _loading = loading;
    }

    private void OnSongCalibrationChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || !double.IsFinite(args.NewValue) || LyricTrack is not { } track ||
            !double.IsFinite(SongOffsetBox.Value) || !double.IsFinite(SongDriftBox.Value)) return;
        var key = LyricCalibration.Key(track);
        var calibration = new LyricCalibration((int)Math.Round(SongOffsetBox.Value), 1 + SongDriftBox.Value / 100, track.Title, track.Artist);
        MutateSettings(s =>
        {
            if (calibration.SafeOffsetMs == 0 && Math.Abs(calibration.SafeScale - 1) < 0.000001) s.SongLyricCalibrations.Remove(key);
            else s.SongLyricCalibrations[key] = calibration;
        });
        LyricsActionStatus.Text = $"已保存本曲校准：{calibration.SafeOffsetMs:+0;-0;0}毫秒，累计偏差{SongDriftBox.Value:+0.###;-0.###;0}%";
    }

    private void OnResetCalibrationClick(object sender, RoutedEventArgs e)
    {
        if (LyricTrack is not { } track) return;
        MutateSettings(s => s.SongLyricCalibrations.Remove(LyricCalibration.Key(track)));
        UpdateLyricsManagement(force: true);
        LyricsActionStatus.Text = "已重置本曲校准，全局时间偏移继续生效";
    }

    private void OnRefreshLyricsClick(object sender, RoutedEventArgs e)
    {
        if (LyricTrack is not { } track) return;
        try
        {
            _lyrics.Refresh(track);
            LyricsActionStatus.Text = _settings.Current.LyricsEnabled ? "正在重新搜索本曲歌词…" : "已清除此曲缓存，开启歌词后会重新搜索";
        }
        catch (Exception ex) { LyricsActionStatus.Text = "重新搜索失败：" + ex.Message; }
    }

    private async void OnImportLyricsClick(object sender, RoutedEventArgs e)
    {
        if (LyricTrack is not { } track) return;
        ImportLyricsButton.IsEnabled = false;
        var token = _importCancellation.Token;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var extension in new[] { ".lrc", ".yrc", ".txt" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null || token.IsCancellationRequested) return;
            await _lyrics.ImportAsync(track, file.Path, token);
            if (!_lyricsClosed) LyricsActionStatus.Text = $"已为《{track.Title}》导入{file.Name}，将优先使用本地歌词";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_lyricsClosed) LyricsActionStatus.Text = "导入失败：" + ex.Message; }
        finally { if (!_lyricsClosed) UpdateLyricsManagement(force: true); }
    }

    private void OnRemoveLocalLyricsClick(object sender, RoutedEventArgs e)
    {
        if (LyricTrack is not { } track) return;
        try
        {
            _lyrics.RemoveLocalLyrics(track);
            UpdateLyricsManagement(force: true);
            LyricsActionStatus.Text = "已移除本曲导入副本，恢复在线匹配（原文件保留）";
        }
        catch (Exception ex) { LyricsActionStatus.Text = "移除失败：" + ex.Message; }
    }

    private async void OnSearchLyricsClick(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || _lyricsClosed || LyricTrack is not { } track)
            return;
        _dialogOpen = true;
        CancellationTokenSource? searchCts = null;
        try
        {
            var queryBox = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Title} {track.Artist}",
                PlaceholderText = "输入歌名或歌手关键词…",
            };
            var searchBtn = new Button { Content = "搜索" };
            var queryRow = new Grid { ColumnSpacing = 8 };
            queryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            queryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(queryBox, 0);
            Grid.SetColumn(searchBtn, 1);
            queryRow.Children.Add(queryBox);
            queryRow.Children.Add(searchBtn);

            var statusText = new TextBlock { Style = (Style)((FrameworkElement)Content).Resources["RowDescStyle"], Text = "正在获取歌词候选…" };
            var progress = new ProgressBar { IsIndeterminate = true };
            var resultsList = new ListView
            {
                MaxHeight = 320,
                SelectionMode = ListViewSelectionMode.Single,
            };

            var body = new StackPanel { Width = 460, Spacing = 10 };
            body.Children.Add(queryRow);
            body.Children.Add(statusText);
            body.Children.Add(progress);
            body.Children.Add(resultsList);

            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "选择歌词候选 / 手动搜词",
                Content = body,
                PrimaryButtonText = "使用所选歌词",
                CloseButtonText = "关闭",
                IsPrimaryButtonEnabled = false,
                DefaultButton = ContentDialogButton.Close,
            };

            resultsList.SelectionChanged += (_, _) =>
                dialog.IsPrimaryButtonEnabled = resultsList.SelectedItem is ListViewItem { Tag: LyricCandidateOption };

            async Task RunSearchAsync(string? customQuery)
            {
                searchCts?.Cancel();
                searchCts?.Dispose();
                searchCts = CancellationTokenSource.CreateLinkedTokenSource(_importCancellation.Token);
                var token = searchCts.Token;
                searchBtn.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                dialog.IsPrimaryButtonEnabled = false;
                resultsList.Items.Clear();
                statusText.Text = string.IsNullOrWhiteSpace(customQuery)
                    ? $"正在按当前曲目匹配候选：{track.Title}…"
                    : $"正在搜索：{customQuery}…";
                try
                {
                    var items = await _lyrics.SearchCandidatesAsync(track, customQuery, token);
                    if (token.IsCancellationRequested || _lyricsClosed) return;
                    foreach (var item in items)
                    {
                        var timing = item.HasWordTiming ? "逐字" : item.IsSynced ? "逐行" : "无时间轴";
                        var extras = (item.HasTranslation ? " · 译文" : "") + (item.HasRomaji ? " · 罗马音" : "");
                        var stack = new StackPanel { Spacing = 2, Padding = new Thickness(0, 4, 0, 4) };
                        stack.Children.Add(new TextBlock
                        {
                            Text = $"{item.Title} — {item.Artist}（{item.Duration:m\\:ss}）",
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        });
                        stack.Children.Add(new TextBlock
                        {
                            Text = $"{item.Source} · {timing}{extras}",
                            FontSize = 12,
                            Opacity = 0.75,
                        });
                        if (!string.IsNullOrEmpty(item.Preview))
                        {
                            stack.Children.Add(new TextBlock
                            {
                                Text = item.Preview,
                                FontSize = 12,
                                Opacity = 0.6,
                                MaxLines = 1,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                            });
                        }
                        resultsList.Items.Add(new ListViewItem { Content = stack, Tag = item });
                    }
                    statusText.Text = items.Count == 0
                        ? "未找到可用歌词候选，可修改上方关键词再次搜索"
                        : $"共找到 {items.Count} 条候选结果，点击选中后点「使用所选歌词」";
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { statusText.Text = "搜索失败：" + ex.Message; }
                finally
                {
                    if (!token.IsCancellationRequested && !_lyricsClosed)
                    {
                        searchBtn.IsEnabled = true;
                        progress.Visibility = Visibility.Collapsed;
                    }
                }
            }

            searchBtn.Click += (_, _) => _ = RunSearchAsync(queryBox.Text);
            dialog.Loaded += (_, _) => _ = RunSearchAsync(null);
            dialog.Closed += (_, _) => searchCts?.Cancel();

            if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
                resultsList.SelectedItem is ListViewItem { Tag: LyricCandidateOption chosen } && !_lyricsClosed)
            {
                if (_lyrics.HasLocalLyrics(track))
                    _lyrics.RemoveLocalLyrics(track);
                _lyrics.ApplyCandidate(track, chosen);
                LyricsActionStatus.Text = $"已切换为 {chosen.Source} 歌词：{chosen.Title} — {chosen.Artist}";
            }
        }
        catch (Exception ex) { if (!_lyricsClosed) LyricsActionStatus.Text = "选择歌词失败：" + ex.Message; }
        finally
        {
            searchCts?.Cancel();
            searchCts?.Dispose();
            _dialogOpen = false;
        }
    }

    private async void OnManageSavedLyricsClick(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || _lyricsClosed)
            return;
        _dialogOpen = true;
        try
        {
            var container = new StackPanel { Spacing = 8 };
            var scroller = new ScrollViewer { Content = container, MaxHeight = 380, Width = 460 };

            void Rebuild()
            {
                container.Children.Clear();
                var calibrations = _settings.Current.SongLyricCalibrations.ToList();
                var locals = _lyrics.ListLocalLyrics();

                if (calibrations.Count == 0 && locals.Count == 0)
                {
                    container.Children.Add(new TextBlock { Text = "暂无已保存的单曲时间校准或本地导入歌词", Opacity = 0.7 });
                    return;
                }

                if (calibrations.Count > 0)
                {
                    container.Children.Add(new TextBlock { Text = $"单曲时间校准（{calibrations.Count}）", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    foreach (var (key, cal) in calibrations)
                    {
                        var row = new Grid { ColumnSpacing = 8 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        string title = !string.IsNullOrWhiteSpace(cal.Title)
                            ? (string.IsNullOrWhiteSpace(cal.Artist) ? cal.Title : $"{cal.Title} — {cal.Artist}")
                            : $"曲目标识 {key}";
                        info.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
                        info.Children.Add(new TextBlock
                        {
                            Text = $"偏移 {cal.SafeOffsetMs:+0;-0;0} ms · 累计 {(cal.SafeScale - 1) * 100:+0.###;-0.###;0}%",
                            FontSize = 12,
                            Opacity = 0.7,
                        });
                        var del = new Button { Content = "删除", VerticalAlignment = VerticalAlignment.Center };
                        var capturedKey = key;
                        del.Click += (_, _) =>
                        {
                            MutateSettings(s => s.SongLyricCalibrations.Remove(capturedKey));
                            UpdateLyricsManagement(force: true);
                            Rebuild();
                        };
                        Grid.SetColumn(info, 0);
                        Grid.SetColumn(del, 1);
                        row.Children.Add(info);
                        row.Children.Add(del);
                        container.Children.Add(row);
                    }
                }

                if (locals.Count > 0)
                {
                    container.Children.Add(new TextBlock { Text = $"已导入本地歌词（{locals.Count}）", Margin = new Thickness(0, 8, 0, 0), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    foreach (var item in locals)
                    {
                        var row = new Grid { ColumnSpacing = 8 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        string title = !string.IsNullOrWhiteSpace(item.Title)
                            ? (string.IsNullOrWhiteSpace(item.Artist) ? item.Title : $"{item.Title} — {item.Artist}")
                            : item.FileName;
                        info.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
                        info.Children.Add(new TextBlock { Text = $"文件：{item.FileName}", FontSize = 12, Opacity = 0.7 });
                        var del = new Button { Content = "移除", VerticalAlignment = VerticalAlignment.Center };
                        var capturedKey = item.Key;
                        del.Click += (_, _) =>
                        {
                            _lyrics.RemoveLocalLyricsByKey(capturedKey);
                            UpdateLyricsManagement(force: true);
                            Rebuild();
                        };
                        Grid.SetColumn(info, 0);
                        Grid.SetColumn(del, 1);
                        row.Children.Add(info);
                        row.Children.Add(del);
                        container.Children.Add(row);
                    }
                }
            }

            Rebuild();
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "已保存校准与本地歌词",
                Content = scroller,
                CloseButtonText = "完成",
                DefaultButton = ContentDialogButton.Close,
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex) { if (!_lyricsClosed) LyricsActionStatus.Text = "打开管理窗口失败：" + ex.Message; }
        finally { _dialogOpen = false; }
    }
}
