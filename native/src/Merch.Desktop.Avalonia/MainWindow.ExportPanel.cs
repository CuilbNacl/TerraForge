using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private OutputOptions _outputOptions = new();
    private readonly Button _advancedExport = new() { Content = "···", Focusable = false };
    private readonly StackPanel _outputLinks = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly DispatcherTimer _noticeTimer = new();
    private readonly ProgressBar _outputProgress = new() { Width = 84, Height = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _activityLabel = new() { FontSize = UiTypography.Small, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _activity = new() { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 7, IsVisible = false };
    private Func<bool, string>? _activityText;
    private bool _activityError;
    private string[] _lastOutputs = [];
    private int _exportSequence;

    private Control ActivityArea(Control normal)
    {
        Grid.SetColumn(_activityLabel, 1);
        Grid.SetColumn(_outputLinks, 2);
        _activity.Children.Add(_outputProgress);
        _activity.Children.Add(_activityLabel);
        _activity.Children.Add(_outputLinks);
        _noticeTimer.Tick += (_, _) => HideActivity();
        _advancedExport.Click += (_, _) => ShowAdvancedExport();
        return new Grid { Children = { normal, _activity }, ClipToBounds = true };
    }

    private void RefreshActivity()
    {
        _activity.Background = _theme.Panel;
        _activityLabel.Foreground = _activityError ? _theme.DangerText : _theme.Text;
        _outputProgress.Foreground = _theme.Accent;
        _activityLabel.Text = _activityText?.Invoke(_english);
        ToolTip.SetTip(_activityLabel, _activityLabel.Text);
        ToolTip.SetTip(_advancedExport, PT("高级导出 · 格式、命名与最近输出", "Advanced export · Format, names and latest files"));
        global::Avalonia.Automation.AutomationProperties.SetName(_advancedExport, PT("高级导出", "Advanced export"));
        if (_outputLinks.Children.Count > 0) FillLinks(_outputLinks, Launcher);
    }

    private void HideActivity()
    {
        _noticeTimer.Stop();
        _activity.IsVisible = false;
        _activityText = null;
        _outputLinks.Children.Clear();
    }

    private void CancelOutput()
    {
        HideActivity();
        SetStatus(en => I18n.T(en, "已取消导出。", "Export cancelled."));
    }

    private void Notice(Func<bool, string> message, bool error = false, bool links = false)
    {
        if (_closed) return;
        SetStatus(message);
        if (_exporting && !links && !error) return;
        _noticeTimer.Stop();
        _activityText = message;
        _activityError = error;
        _outputLinks.Children.Clear();
        _outputProgress.IsVisible = false;
        RefreshActivity();
        if (links && _lastOutputs.Length > 0) FillLinks(_outputLinks, Launcher);
        _activity.IsVisible = true;
        _noticeTimer.Interval = TimeSpan.FromSeconds(links || error ? 10 : 4);
        _noticeTimer.Start();
    }

    private void FillLinks(StackPanel row, ILauncher launcher)
    {
        row.Children.Clear();
        void Link(string label, string path, bool folder)
        {
            var button = BrowseButton(label);
            button.Padding = new Thickness(6, 1);
            button.Height = 21;
            ToolTip.SetTip(button, path);
            button.Click += async (_, _) =>
            {
                try
                {
                    using IStorageItem? item = folder ? await StorageProvider.TryGetFolderFromPathAsync(path)
                        : await StorageProvider.TryGetFileFromPathAsync(path);
                    if (item == null || !await launcher.LaunchFileAsync(item))
                        throw new IOException(PT("文件已移动或没有关联的应用", "File moved or no associated app"));
                }
                catch (Exception ex) { Notice(en => I18n.T(en, $"无法打开：{ex.Message}", $"Cannot open: {ex.Message}"), error: true); }
            };
            row.Children.Add(button);
        }
        foreach (var path in _lastOutputs)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".psd" or ".png") Link(PT("打开 ", "Open ") + extension[1..].ToUpperInvariant(), path, false);
        }
        if (_lastOutputs.Length > 0 && Path.GetDirectoryName(_lastOutputs[0]) is { } dir)
            Link(PT("打开目录", "Folder"), dir, true);
    }

    private void ReportStep(int step, string zh, string en)
    {
        if (_closed || !_exporting) return;
        _noticeTimer.Stop();
        _activityText = english => $"{step} / 5    " + I18n.T(english, zh, en);
        _activityError = false;
        _outputLinks.Children.Clear();
        _outputProgress.IsVisible = true;
        _outputProgress.Maximum = 5;
        _outputProgress.Value = step;
        RefreshActivity();
        _activity.IsVisible = true;
    }

    private void ReportEncoding(int sequence, string format) => Dispatcher.UIThread.Post(() =>
    {
        if (_exporting && sequence == _exportSequence && _outputProgress.IsVisible && _outputProgress.Value <= 4)
            ReportStep(4, "正在编码 " + format, "Encoding " + format);
    });

    private async Task RunOutputAsync(OutputOptions options, bool advanced)
    {
        if (_closed || _exporting || _loadingProject || _selectedTemplate == null) return;
        if (advanced && !OutputOptions.ValidStem(options.Stem(SafeFileStem(_selectedTemplate.Id), _projectPath)))
        {
            Notice(en => I18n.T(en, "请检查导出文件名。", "Check the output file name."), error: true);
            return;
        }
        _exporting = true;
        ++_exportSequence;
        ReportStep(1, "检查素材和导出参数", "Checking sources and settings");
        try
        {
            if (options.Kind == OutputKind.Both) await WriteBothAsync(options, advanced);
            else await WriteSingleAsync(options, advanced);
        }
        finally
        {
            _exporting = false;
            if (_outputProgress.IsVisible) HideActivity();
        }
    }

    private void OutputDone(OutputOptions options, bool advanced, Func<bool, string> message, params string?[] paths)
    {
        _lastOutputs = paths.OfType<string>().Where(Path.IsPathFullyQualified).ToArray();
        var folder = _lastOutputs.Length > 0 ? Path.GetDirectoryName(_lastOutputs[0]) : _outputOptions.Folder;
        _outputOptions = (advanced ? options : _outputOptions) with { Folder = folder };
        SavePrefs();
        Notice(message, links: true);
    }

    private async Task<IStorageFolder?> OutputFolderAsync()
    {
        if (_outputOptions.Folder is not { } dir) return null;
        try { return await StorageProvider.TryGetFolderFromPathAsync(dir); }
        catch (Exception) { return null; } // A missing previous folder must not block a fresh choice.
    }

    private void ShowAdvancedExport()
    {
        if (_selectedTemplate is not { } template || _exporting || _loadingProject) return;
        var panel = new StackPanel { Background = _theme.Panel, Spacing = 9, Width = 384 };
        var fly = new Flyout { Content = panel, Placement = PlacementMode.Bottom };
        panel.Children.Add(_theme.PopupHeading(BrowseLabel(PT("高级导出", "Advanced export"), 16, true), "OUT"));
        panel.Children.Add(BrowseLabel(TemplateName(template) + "   ·   " + Describe(template).Pixels));
        var formats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(formats);
        var naming = new ComboBox { ItemsSource = new[] { PT("模板 ID", "Template ID"), PT("工程名称", "Project name"),
            PT("自定义", "Custom") }, SelectedIndex = (int)_outputOptions.Naming, HorizontalAlignment = HorizontalAlignment.Stretch };
        var label = BrowseLabel(PT("文件命名", "File name"), 12, true);
        var line = new Grid { ColumnDefinitions = new("110,*"), Children = { label, naming } };
        Grid.SetColumn(naming, 1);
        panel.Children.Add(line);
        var custom = new TextBox { Text = _outputOptions.Custom, MaxLength = 150, PlaceholderText = PT("输入名称，无需扩展名", "Name without extension") };
        panel.Children.Add(custom);
        var preview = new TextBlock { FontSize = UiTypography.Body, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2 };
        if (_theme.IsIndustrial) preview.FontFamily = UiTypography.ColorValue;
        panel.Children.Add(new Border { Background = _theme.InputBg, CornerRadius = _theme.FrameRadius(UiMetrics.Tile), Padding = new Thickness(10), Child = preview });
        var location = BrowseLabel(_outputOptions.Folder ?? PT("导出时选择保存位置", "Choose destination at export"));
        ToolTip.SetTip(location, _outputOptions.Folder);
        panel.Children.Add(location);
        var start = BrowseButton(PT("选择保存位置并导出…", "Choose destination and export…"), true);
        if (_theme.IsIndustrial) _theme.StylePrimary(start);
        start.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(start);
        panel.Children.Add(BrowseLabel(PT("成功后记住设置。顶部快捷导出仍用模板 ID 命名。", "Settings saved on success. Quick export uses the template ID.")));
        if (_lastOutputs.Length > 0)
        {
            var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            FillLinks(links, Launcher);
            panel.Children.Add(BrowseLabel(PT("上次导出", "Last export"), 12, true));
            panel.Children.Add(links);
        }
        var kind = _outputOptions.Kind;
        OutputOptions Selection() => new(kind, (OutputName)naming.SelectedIndex, custom.Text?.Trim() ?? "");
        void Refresh()
        {
            for (int i = 0; i < formats.Children.Count; i++) StyleBrowseButton((Button)formats.Children[i], i == (int)kind);
            var choice = Selection();
            custom.IsVisible = choice.Naming == OutputName.Custom;
            string stem = choice.Stem(SafeFileStem(template.Id), _projectPath);
            start.IsEnabled = OutputOptions.ValidStem(stem);
            preview.Foreground = start.IsEnabled ? _theme.Text : _theme.DangerText;
            preview.Text = start.IsEnabled ? string.Join(Environment.NewLine, choice.Files(stem)) :
                PT("请输入有效的文件名，不能包含路径或保留字符。", "Enter a valid file name without paths or reserved characters.");
            ToolTip.SetTip(preview, preview.Text);
        }
        foreach (string text in new[] { "PNG + PSD", PT("宣传 PNG", "Promo PNG"), PT("印刷 PSD", "Print PSD") })
        {
            var button = BrowseButton(text);
            var selected = (OutputKind)formats.Children.Count;
            button.Click += (_, _) => { kind = selected; Refresh(); };
            formats.Children.Add(button);
        }
        naming.SelectionChanged += (_, _) => Refresh();
        custom.TextChanging += (_, _) => Refresh();
        start.Click += async (_, _) =>
        {
            if (!start.IsEnabled || _selectedTemplate != template) return;
            var options = Selection();
            fly.Hide();
            await RunOutputAsync(options, advanced: true);
        };
        Refresh();
        fly.ShowMenuAt(_advancedExport);
    }
}
