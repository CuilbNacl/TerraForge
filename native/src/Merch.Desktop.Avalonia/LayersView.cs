using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
    private readonly Dictionary<string, bool> _savedVisibility = new(StringComparer.Ordinal);
    private WriteableBitmap? _bmp;

    public Func<string, int, bool>? CanCommitExport { get; set; }

    private readonly Border _canvasFrame = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly Border _panelCard = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
    private readonly CheckBox _compositeMode = new() { IsChecked = true };
    private readonly StackPanel _checksPanel = new() { Spacing = 5 };
    private readonly ListBox _list = new() { MaxHeight = 200 };
    private readonly Button _exportBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _panelTitle = new() { FontSize = 13, FontWeight = FontWeight.Bold };
    private readonly TextBlock _visHint = new() { FontSize = 11 };
    private readonly TextBlock _singleHint = new() { FontSize = 11 };
    private readonly TextBlock _info = new() { FontSize = 11 };
    private CheckBox[] _visibleBoxes = [];

    public LayersView(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;

        _canvasFrame.Child = _preview;
        var panelBody = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _panelTitle,
                _compositeMode,
                _visHint,
                new ScrollViewer { MaxHeight = 260, Content = _checksPanel },
                _singleHint,
                _list,
                _exportBtn,
                _info
            }
        };
        _panelCard.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = panelBody
        };

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,292"), ColumnSpacing = 18, Margin = new Thickness(20) };
        var leftWrap = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        leftWrap.Children.Add(_canvasFrame);
        layout.Children.Add(leftWrap);
        Grid.SetColumn(_panelCard, 1);
        _panelCard.VerticalAlignment = VerticalAlignment.Stretch;
        layout.Children.Add(_panelCard);
        Content = layout;

        _compositeMode.IsCheckedChanged += (_, _) => UpdatePreview();
        _list.SelectionChanged += (_, _) => { if (_compositeMode.IsChecked != true) UpdatePreview(); };
        _exportBtn.Click += async (_, _) => await ExportCurrentAsync();
        DetachedFromVisualTree += (_, _) => { _detached = true; Interlocked.Increment(ref _resultRev); DisposeBitmap(); };
        AttachedToVisualTree += (_, _) => _detached = false;

        ApplyThemeAndLanguage(_theme, _english);
    }

    public void ApplyThemeAndLanguage(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;
        _canvasFrame.Background = theme.Checkerboard;
        _canvasFrame.BorderBrush = theme.Border;
        _canvasFrame.BoxShadow = UiTheme.MakeShadow(theme.ShadowColor);
        _panelCard.Background = theme.Panel;
        _panelCard.BorderBrush = theme.Border;
        _panelTitle.Foreground = theme.Text;
        _panelTitle.Text = I18n.T(english, "印刷 PSD 图层顺序", "Print PSD Layer Order");
        _compositeMode.Foreground = theme.Text;
        _compositeMode.Content = I18n.T(english, "多层可见性合成预览", "Composite Visible Layers");
        _visHint.Foreground = theme.Muted;
        _visHint.Text = I18n.T(english, "勾选参与合成的图层：", "Visible layers:");
        _singleHint.Foreground = theme.Muted;
        _singleHint.Text = I18n.T(english, "单层查看列表：", "Single-layer list:");
        _info.Foreground = theme.Muted;
        _exportBtn.Content = I18n.T(english, "导出当前预览 PNG", "Export Preview PNG");
        UiTheme.StyleButton(_exportBtn, theme.Accent, theme.AccentInk, theme.Accent, weight: FontWeight.Bold, padding: new Thickness(10, 6));
        foreach (var cb in _visibleBoxes) cb.Foreground = theme.Text;
    }

    public void InvalidateResult(string? message = null)
    {
        Interlocked.Increment(ref _resultRev);
        _result = null;
        _currentBuffer = null;
        _exportBtn.IsEnabled = false;
        if (!string.IsNullOrWhiteSpace(message))
            _info.Text = message;
    }

    public void SetResult(RenderResult? result, int mainRevision = 0)
    {
        Interlocked.Increment(ref _resultRev);
        _result = result;
        _sourceMainRevision = mainRevision;
        _checksPanel.Children.Clear();
        _list.ItemsSource = null;
        if (result is null)
        {
            _visibleBoxes = [];
            _currentBuffer = null;
            _exportBtn.IsEnabled = false;
            DisposeBitmap();
            _info.Text = I18n.T(_english, "当前模板尚未就绪", "No rendered layers yet");
            return;
        }

        if (!string.Equals(_lastTemplateId, result.Template.Id, StringComparison.OrdinalIgnoreCase))
        {
            _savedVisibility.Clear();
            _lastTemplateId = result.Template.Id;
        }

        _visibleBoxes = new CheckBox[result.Layers.Count];
        for (int i = result.Layers.Count - 1; i >= 0; i--)
        {
            var l = result.Layers[i];
            string key = $"{l.Role}|{l.Name}";
            bool defaultVis = _savedVisibility.TryGetValue(key, out bool prev)
                ? prev
                : l.Role is not (LayerRole.Back or LayerRole.WhiteInkBack);
            var cb = new CheckBox
            {
                Content = $"[{i}] {l.Name} ({l.Width}×{l.Height})",
                IsChecked = defaultVis,
                Foreground = _theme.Text,
                FontSize = 11.5
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                _savedVisibility[key] = cb.IsChecked == true;
                UpdatePreview();
            };
            _visibleBoxes[i] = cb;
            _checksPanel.Children.Add(cb);
        }
        _list.ItemsSource = result.Layers.Select((l, i) => $"[{i}] {l.Name}").ToList();
        if (result.Layers.Count > 0) _list.SelectedIndex = result.Layers.Count - 1;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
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
            RgbaBuffer buf;
            string desc;
            if (_compositeMode.IsChecked == true)
            {
                var vis = _visibleBoxes.Select(cb => cb.IsChecked == true).ToArray();
                int count = vis.Count(v => v);
                buf = LayerCompositor.Composite(_result.Template.Width, _result.Template.Height, _result.Layers, vis);
                desc = I18n.T(_english,
                    $"合成视图 · 已启用 {count}/{_result.Layers.Count} 层 · {_result.Template.Dpi} DPI",
                    $"Composite · {count}/{_result.Layers.Count} layers · {_result.Template.Dpi} DPI");
            }
            else
            {
                int idx = Math.Clamp(_list.SelectedIndex, 0, Math.Max(0, _result.Layers.Count - 1));
                var layer = _result.Layers[idx];
                buf = layer.Buffer;
                desc = $"{layer.Name} · L{layer.OffsetX} T{layer.OffsetY} · {layer.Width}×{layer.Height} · {_result.Template.Dpi} DPI";
            }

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
            _exportBtn.IsEnabled = true;
            var old = _bmp;
            _bmp = next;
            _preview.Source = next;
            old?.Dispose();
            _info.Text = desc;
        }
        catch (Exception ex) { _exportBtn.IsEnabled = false; _info.Text = ex.GetBaseException().Message; }
    }

    private async Task ExportCurrentAsync()
    {
        if (_exporting || _currentBuffer is null) return;
        string tplId = _currentTemplateId;
        int mainRev = _sourceMainRevision;
        if (!(CanCommitExport?.Invoke(tplId, mainRev) ?? true)) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        _exporting = true;
        var snap = _currentBuffer;
        int dpi = _currentDpi;
        int expectedRev = Volatile.Read(ref _resultRev);
        var guard = CanCommitExport;
        bool IsStillValid() => !_detached && expectedRev == Volatile.Read(ref _resultRev) && (guard?.Invoke(tplId, mainRev) ?? true);
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = I18n.T(_english, "导出图层 PNG", "Export Layer PNG"),
                SuggestedFileName = $"{tplId.Replace(':', '_')}-layer",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
                ShowOverwritePrompt = true
            });
            if (file is null) return;
            using var sf = file;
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
