using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Merch.Core;
using Merch.Rendering;

namespace Merch.Desktop.Avalonia;

/// <summary>
/// Inline Layer Inspector view embedded directly inside the main stage.
/// Uses LayerCompositor (explicit RGBA8888 unpremul ReadPixels) to eliminate Windows BGRA/RGBA color shift.
/// </summary>
internal sealed class LayersView : UserControl
{
    private RenderResult? _result;
    private bool _english;
    private UiTheme _theme;
    private bool _exporting;
    private volatile bool _detached;
    private int _resultRev;
    private int _sourceMainRevision;
    private RgbaBuffer? _currentBuffer;
    private int _currentDpi = 600;
    private string _currentTemplateId = "layer";
    private string? _lastTemplateId;
    private readonly Dictionary<(LayerRole Role, string Name, int Occurrence), bool> _savedVisibility = new();
    private readonly List<WriteableBitmap> _thumbs = [];
    private readonly Button _showAll = new(), _defaults = new();
    private int _selected = -1;
    private bool _syncing;
    private WriteableBitmap? _bmp;

    public Func<string, int, bool>? CanCommitExport { get; set; }

    private readonly Border _canvasFrame = new() { BorderThickness = new Thickness(1), CornerRadius = UiMetrics.Card, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    internal Control Inspector => _panelCard;
    private readonly Border _panelCard = new() { BorderThickness = new Thickness(1), CornerRadius = UiMetrics.Panel, Padding = new Thickness(14) };
    private readonly CheckBox _compositeMode = new() { IsChecked = true };
    private readonly StackPanel _checksPanel = new() { Spacing = 5 };
    private readonly Button _exportBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly WheelScrollViewer _panelScroll;
    private readonly StackPanel _panelBody;
    private readonly TextBlock _visHint = new() { FontSize = UiTypography.Small };
    private readonly TextBlock _soloName = new() { IsVisible = false, FontSize = UiTypography.Body,
        FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock _info = new() { FontSize = UiTypography.Small, TextWrapping = TextWrapping.Wrap };
    private CheckBox[] _visibleBoxes = [];

    // Entries are appended in the visible PSD order (front, then back),
    // while the compositor and solo commands keep their original indices.
    private readonly List<(int Index, Border Segment, InspectorHatch Hatch)> _indicators = [];
    private readonly global::Avalonia.Controls.Primitives.UniformGrid _meter = new()
    {
        Rows = 1, Height = 6, IsVisible = false, IsHitTestVisible = false
    };
    private readonly Border _heading = new();
    private readonly Border _terrain = new() { Margin = new(-13), IsHitTestVisible = false };

    private Control SideHeading(string side, bool back, int count)
    {
        var number = new TextBlock { Text = back ? "02" : "01", FontSize = 11, FontWeight = FontWeight.Bold,
            FontFamily = UiTypography.ColorValue, Foreground = _theme.AccentInk, HorizontalAlignment = HorizontalAlignment.Center };
        var badge = new Border { Background = _theme.Signal, Width = 22, Padding = new(0, 1), Child = number };
        var name = new TextBlock { Text = _english ? side.ToUpperInvariant() : side + (back ? "   /   BACK" : "   /   FRONT"),
            FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = _theme.Text, VerticalAlignment = VerticalAlignment.Center };
        var rule = new Border { Height = 1, Background = _theme.Border };
        var total = new TextBlock { Text = count.ToString("00"), FontFamily = UiTypography.ColorValue,
            Foreground = _theme.Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), ColumnSpacing = 6, Margin = new(0, 6, 0, 2),
            Children = { badge, name, rule, total } };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(rule, 2);
        Grid.SetColumn(total, 3);
        return header;
    }

    private void AddIndicator(int index, Grid inner)
    {
        var segment = new Border { BorderThickness = new(1), Margin = new(1, 0) };
        _meter.Children.Add(segment);
        var hatch = new InspectorHatch(_theme.Accent) { IsVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right };
        inner.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(hatch, 2);
        inner.Children.Add(hatch);
        _indicators.Add((index, segment, hatch));
        // Outside the image so the marks don't cover a thumbnail's pixels.
        var brackets = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M6,0 H0 V6 M34,0 H40 V6 M0,36 V42 H6 M34,42 H40 V36"),
            Stroke = _theme.Muted, StrokeThickness = 1, Margin = new(-1), Width = 40, Height = 42,
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        };
        inner.Children.Add(brackets);
    }

    private void RefreshIndicators()
    {
        _meter.IsVisible = _indicators.Count > 0;
        bool composite = _compositeMode.IsChecked == true;
        _soloName.IsVisible = _theme.IsIndustrial && !composite && _result != null &&
            _selected >= 0 && _selected < _result.Layers.Count;
        if (_soloName.IsVisible)
        {
            string name = _result!.Layers[_selected].Name;
            _soloName.Text = I18n.T(_english, "单看", "Solo") + $"  [{_selected}]  {name}";
            ToolTip.SetTip(_soloName, name);
        }
        foreach (var (index, segment, hatch) in _indicators)
        {
            bool active = composite ? _visibleBoxes[index].IsChecked == true : _selected == index;
            segment.Background = active ? _theme.Signal : _theme.TabsBg;
            segment.BorderBrush = active ? _theme.AccentTintBorder : _theme.DropzoneBorder;
            hatch.IsVisible = !composite && active;
        }
    }

    public LayersView(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;

        _canvasFrame.Child = _preview;
        _panelBody = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _heading,
                _compositeMode,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _showAll, _defaults } },
                _visHint,
                _exportBtn,
                _soloName,
                _info,
                _meter,
                _checksPanel
            }
        };
        _panelScroll = new WheelScrollViewer
        {
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _panelBody
        };

        _panelCard.Child = new Grid { Children = { _terrain, _panelScroll } };

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,292"), ColumnSpacing = 12, Margin = new Thickness(12) };
        var leftWrap = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        leftWrap.Children.Add(_canvasFrame);
        layout.Children.Add(leftWrap);
        Grid.SetColumn(_panelCard, 1);
        _panelCard.VerticalAlignment = VerticalAlignment.Stretch;
        layout.Children.Add(_panelCard);
        Content = layout;

        _compositeMode.IsCheckedChanged += (_, _) => { if (!_syncing) UpdatePreview(); };
        _showAll.Click += (_, _) => SetVisibility(true);
        _defaults.Click += (_, _) => SetVisibility(false);
        _exportBtn.Click += async (_, _) => await ExportCurrentAsync();
        DetachedFromVisualTree += (_, _) => { _detached = true; Interlocked.Increment(ref _resultRev); DisposeBitmap(); ClearRows(); };
        AttachedToVisualTree += (_, _) => _detached = false;

        ApplyThemeAndLanguage(_theme, _english);
    }

    public void ApplyThemeAndLanguage(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;
        Background = theme.Editor.InstrumentGrid;
        _canvasFrame.CornerRadius = theme.FrameRadius(UiMetrics.Card);
        _panelCard.CornerRadius = theme.FrameRadius(UiMetrics.Panel);
        _canvasFrame.Background = theme.Checkerboard;
        _canvasFrame.BorderBrush = theme.Border;
        _canvasFrame.BoxShadow = theme.PreviewShadow;
        _panelCard.Background = theme.Panel;
        _panelCard.BorderBrush = theme.Border;
        // Reserve the existing right inset for Fluent's overlay scrollbar on small windows.
        _panelScroll.Margin = theme.IsIndustrial ? new Thickness(0, 0, -12, 0) : default;
        _panelBody.Margin = theme.IsIndustrial ? new Thickness(0, 0, 12, 0) : default;
        _terrain.Child = theme.IsIndustrial ? new InspectorTerrain(theme, 0) : null;
        var title = new TextBlock { Text = I18n.T(english, "印刷 PSD 图层顺序", "Print PSD Layer Order"),
            Foreground = theme.Text, FontSize = UiTypography.Emphasis, FontWeight = FontWeight.Bold };
        _heading.Child = theme.IsIndustrial ? theme.InspectorHeading("PSD", title, "LAYER INSPECTOR", 5) : title;
        _compositeMode.Foreground = theme.Text;
        _compositeMode.Content = I18n.T(english, "多层可见性合成预览", "Composite Visible Layers");
        _visHint.Foreground = theme.Muted;
        _visHint.TextWrapping = TextWrapping.Wrap;
        _visHint.Text = I18n.T(english, "勾选合成 · 点缩略图单看，再点返回", "Check to mix · Click a thumbnail to isolate or return");
        _showAll.Content = I18n.T(english, "显示全部", "Show all");
        _defaults.Content = I18n.T(english, "恢复默认", "Defaults");
        foreach (var b in new[] { _showAll, _defaults })
            theme.StyleLayerTool(b);
        _info.Foreground = theme.Muted;
        _soloName.Foreground = theme.Accent;
        theme.CommandLabel(_exportBtn, I18n.T(english, "导出当前预览 PNG", "Export Preview PNG"), WorkbenchIcon.Export);
        theme.StylePrimary(_exportBtn);
        if (_result != null)
        {
            BuildRows(_result);
            if (_currentBuffer != null) _info.Text = DescribeSelection(_result);
        }
    }

    public void InvalidateResult(string? message = null)
    {
        Interlocked.Increment(ref _resultRev);
        _result = null;
        ClearRows();
        DisposeBitmap();
        _currentBuffer = null;
        _exportBtn.IsEnabled = false;
        if (!string.IsNullOrWhiteSpace(message))
            _info.Text = message;
    }

    public void SetResult(RenderResult? result, int mainRevision = 0)
    {
        if (!_detached && !_exporting && result is not null && ReferenceEquals(result, _result)
            && _sourceMainRevision == mainRevision && _bmp is not null && _currentBuffer is not null)
            return;
        Interlocked.Increment(ref _resultRev);
        _result = result;
        _sourceMainRevision = mainRevision;
        if (result is null)
        {
            ClearRows();
            _currentBuffer = null;
            _exportBtn.IsEnabled = false;
            DisposeBitmap();
            _info.Text = I18n.T(_english, "当前模板尚未就绪", "No rendered layers yet");
            return;
        }

        if (!string.Equals(_lastTemplateId, result.Template.Id, StringComparison.OrdinalIgnoreCase))
        {
            _savedVisibility.Clear();
            _selected = -1;
            _syncing = true;
            _compositeMode.IsChecked = true;
            _syncing = false;
            _lastTemplateId = result.Template.Id;
        }

        _selected = _selected < 0 || _selected >= result.Layers.Count ? result.Layers.Count - 1 : _selected;
        BuildRows(result);
        UpdatePreview();
    }

    private void ClearRows()
    {
        _panelScroll.Scroll.Stop();
        _indicators.Clear();
        _meter.Children.Clear();
        _meter.IsVisible = false;
        _soloName.IsVisible = false;
        _soloName.Text = null;
        ToolTip.SetTip(_soloName, null);
        _checksPanel.Children.Clear();
        _visibleBoxes = [];
        foreach (var thumb in _thumbs) thumb.Dispose();
        _thumbs.Clear();
    }

    private void BuildRows(RenderResult result)
    {
        ClearRows();
        var keys = LayerInspection.Keys(result.Layers).ToArray();
        _visibleBoxes = new CheckBox[keys.Length];
        foreach (bool back in new[] { false, true })
        {
            var indices = Enumerable.Range(0, keys.Length).Reverse().Where(i => LayerInspection.IsBack(keys[i].Role) == back).ToArray();
            if (indices.Length == 0) continue;
            string side = back ? I18n.T(_english, "背面", "Back") : I18n.T(_english, "正面", "Front");
            _checksPanel.Children.Add(_theme.IsIndustrial ? SideHeading(side, back, indices.Length)
                : new TextBlock { Text = $"{side}   ·   {indices.Length}", Foreground = _theme.Muted,
                FontSize = UiTypography.Small, FontWeight = FontWeight.SemiBold, Margin = new(0, 5, 0, 0) });
            foreach (int index in indices)
            {
                var layer = result.Layers[index];
                var key = keys[index];
                var cb = new CheckBox { IsChecked = _savedVisibility.GetValueOrDefault(key, !back), VerticalAlignment = VerticalAlignment.Center };
                global::Avalonia.Automation.AutomationProperties.SetName(cb, layer.Name);
                cb.IsCheckedChanged += (_, _) =>
                {
                    _savedVisibility[key] = cb.IsChecked == true;
                    if (!_syncing) SelectLayer(index, true);
                };
                _visibleBoxes[index] = cb;
                var thumb = Thumbnail(layer.Buffer);
                _thumbs.Add(thumb);
                var tile = new Border { Background = _theme.Checkerboard, Width = 38, Height = 40,
                    Child = new Image { Source = thumb, Stretch = Stretch.Uniform } };
                var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(new TextBlock { Text = layer.Name, FontSize = UiTypography.Body, Foreground = _theme.Text, TextTrimming = TextTrimming.CharacterEllipsis });
                labels.Children.Add(new TextBlock { Text = $"[{index}] {layer.Width}×{layer.Height}", FontSize = UiTypography.Caption, Foreground = _theme.Muted });
                var inner = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 7, Children = { tile, labels } };
                Grid.SetColumn(labels, 1);
                if (_theme.IsIndustrial)
                {
                    var dimensions = (TextBlock)labels.Children[1];
                    dimensions.FontFamily = UiTypography.ColorValue;
                    dimensions.TextTrimming = TextTrimming.CharacterEllipsis;
                    AddIndicator(index, inner);
                }
                var solo = new Button { Content = inner, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                ToolTip.SetTip(solo, layer.Name + Environment.NewLine + I18n.T(_english, "单独查看 / 返回合成", "Isolate / return to composite"));
                solo.Click += (_, _) => SelectLayer(index, _compositeMode.IsChecked != true && _selected == index);
                var png = new Button { Content = "PNG", VerticalAlignment = VerticalAlignment.Center };
                _theme.StyleLayerSave(png);
                ToolTip.SetTip(png, I18n.T(_english, "导出此层 · ", "Export layer · ") + layer.Name);
                png.Click += async (_, _) => await ExportCurrentAsync(index);
                var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 4, Children = { cb, solo, png } };
                Grid.SetColumn(solo, 1);
                Grid.SetColumn(png, 2);
                row.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if (e.KeyModifiers != KeyModifiers.Alt || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                    e.Handled = true;
                    SelectLayer(index, false);
                }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
                _checksPanel.Children.Add(row);
            }
        }
        StyleSelection();
    }

    private static WriteableBitmap Thumbnail(RgbaBuffer buffer)
    {
        double scale = Math.Min(1, 96d / Math.Max(buffer.Width, buffer.Height));
        int w = Math.Max(1, (int)Math.Round(buffer.Width * scale)), h = Math.Max(1, (int)Math.Round(buffer.Height * scale));
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var data = bmp.Lock();
        var row = new byte[4 * w];
        for (int y = 0; y < h; y++)
        {
            int offset = (int)((y + 0.5) * buffer.Height / h) * buffer.Width;
            for (int x = 0; x < w; x++)
                Buffer.BlockCopy(buffer.Pixels, 4 * (offset + (int)((x + 0.5) * buffer.Width / w)), row, 4 * x, 4);
            Marshal.Copy(row, 0, data.Address + y * data.RowBytes, row.Length);
        }
        return bmp;
    }

    private void StyleSelection()
    {
        RefreshIndicators();
        for (int i = 0; i < _visibleBoxes.Length; i++)
        {
            bool selected = _compositeMode.IsChecked != true && _selected == i;
            var row = (Grid)_visibleBoxes[i].Parent!;
            var item = (Button)row.Children[1];
            _theme.StyleLayerRow(item, selected);
            item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (_theme.IsIndustrial && selected)
            {
                item.BorderThickness = new(3, 1, 1, 1);
                item.BorderBrush = _theme.Signal;
                item.Padding = new(2, 4, 4, 4);
            }
        }
    }

    private void SelectLayer(int index, bool composite)
    {
        _syncing = true;
        _selected = index;
        _compositeMode.IsChecked = composite;
        _syncing = false;
        UpdatePreview();
    }

    private void SetVisibility(bool all)
    {
        if (_result == null) return;
        _syncing = true;
        for (int i = 0; i < _visibleBoxes.Length; i++)
            _visibleBoxes[i].IsChecked = all || !LayerInspection.IsBack(_result.Layers[i].Role);
        SelectLayer(_selected, true);
    }

    private string DescribeSelection(RenderResult result)
    {
        if (_compositeMode.IsChecked == true)
        {
            int count = _visibleBoxes.Count(c => c.IsChecked == true);
            return I18n.T(_english,
                $"合成视图 · 已启用 {count}/{result.Layers.Count} 层 · {result.Template.Dpi} DPI",
                $"Composite · {count}/{result.Layers.Count} layers · {result.Template.Dpi} DPI");
        }
        var layer = result.Layers[_selected];
        if (_theme.IsIndustrial)
            return $"X {layer.OffsetX}  Y {layer.OffsetY}   ·   {layer.Width}×{layer.Height}   ·   {result.Template.Dpi} DPI";
        return $"{layer.Name} · L{layer.OffsetX} T{layer.OffsetY} · {layer.Width}×{layer.Height} · {result.Template.Dpi} DPI";
    }

    private void UpdatePreview()
    {
        Interlocked.Increment(ref _resultRev);
        StyleSelection();
        if (_result is null || _result.Layers.Count == 0)
        {
            _currentBuffer = null;
            _exportBtn.IsEnabled = false;
            DisposeBitmap();
            _info.Text = I18n.T(_english, "当前模板无可用图层", "No layers available");
            return;
        }
        try
        {
            var buf = _compositeMode.IsChecked == true
                ? LayerCompositor.Composite(_result.Template.Width, _result.Template.Height, _result.Layers,
                    _visibleBoxes.Select(cb => cb.IsChecked == true).ToArray())
                : _result.Layers[_selected].Buffer;

            var next = new WriteableBitmap(new PixelSize(buf.Width, buf.Height), new Vector(96, 96),
                PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            try
            {
                using var lk = next.Lock();
                int stride = buf.Width * 4;
                for (int y = 0; y < buf.Height; y++)
                    Marshal.Copy(buf.Pixels, y * stride, lk.Address + y * lk.RowBytes, stride);
            }
            catch
            {
                next.Dispose();
                throw;
            }
            _currentBuffer = buf;
            _currentDpi = _result.Template.Dpi;
            _currentTemplateId = _result.Template.Id;
            _exportBtn.IsEnabled = !_exporting;
            var old = _bmp;
            _bmp = next;
            _preview.Source = next;
            old?.Dispose();
            _info.Text = DescribeSelection(_result);
        }
        catch (Exception ex) { _currentBuffer = null; DisposeBitmap(); _exportBtn.IsEnabled = false; _info.Text = ex.GetBaseException().Message; }
    }

    private async Task ExportCurrentAsync(int? layerIndex = null)
    {
        if (_exporting || _currentBuffer is null) return;
        string tplId = _currentTemplateId;
        int mainRev = _sourceMainRevision;
        if (!(CanCommitExport?.Invoke(tplId, mainRev) ?? true)) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        _exporting = true;
        _exportBtn.IsEnabled = false;
        var snap = layerIndex is int i ? _result!.Layers[i].Buffer : _currentBuffer;
        string suffix = layerIndex.HasValue ? $"-layer-{layerIndex.Value:00}" : "-layer";
        int dpi = _currentDpi;
        int expectedRev = Volatile.Read(ref _resultRev);
        var guard = CanCommitExport;
        bool IsStillValid() => !_detached && expectedRev == Volatile.Read(ref _resultRev) && (guard?.Invoke(tplId, mainRev) ?? true);
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = I18n.T(_english, "导出图层 PNG", "Export Layer PNG"),
                SuggestedFileName = $"{tplId.Replace(':', '_')}{suffix}",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
                ShowOverwritePrompt = true
            });
            if (file is null) return;
            using var sf = file;
            if (top is MainWindow owner) await owner.CheckOutputAsync(file.TryGetLocalPath());
            if (!IsStillValid() || _currentBuffer is null)
            {
                _info.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
                return;
            }
            byte[] encoded = await Task.Run(() =>
            {
                using var ms = new MemoryStream();
                PngExport.Write(ms, snap, dpi);
                return ms.ToArray();
            });
            if (!IsStillValid() || _currentBuffer is null)
            {
                _info.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
                return;
            }
            string? localPath = sf.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await Task.Run(() => PairedExportWriter.WriteSingleAtomic(localPath, encoded, isPsd: false, preCommitGuard: IsStillValid));
            }
            else
            {
                await using var stream = await sf.OpenWriteAsync();
                if (!IsStillValid())
                {
                    _info.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
                    return;
                }
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(encoded);
            }
            if (expectedRev == Volatile.Read(ref _resultRev))
                _info.Text = I18n.T(_english, $"已导出 {sf.Name}", $"Exported {sf.Name}");
        }
        catch (OperationCanceledException)
        {
            _info.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
        }
        catch (Exception ex) { _info.Text = ex.GetBaseException().Message; }
        finally { _exporting = false; _exportBtn.IsEnabled = _currentBuffer is not null && (CanCommitExport?.Invoke(_currentTemplateId, _sourceMainRevision) ?? true); }
    }

    private void DisposeBitmap()
    {
        _preview.Source = null;
        _bmp?.Dispose();
        _bmp = null;
    }
}
