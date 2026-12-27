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
using Merch.Rendering.Templates.Akmt;

namespace Merch.Desktop.Avalonia;

/// <summary>
/// Inline Promo Sheet preview embedded inside the main window preview stage (no popup window).
/// </summary>
internal sealed class PromoView : UserControl
{
    private readonly RenderService _renderer;
    private readonly string _assets;
    private readonly SwatchStore _swatches;
    private readonly PromoSettingsState _settings;
    private UiTheme _theme;
    private bool _english;

    private DocumentSnapshot? _doc;
    private RenderResult? _result;
    private AkmtTemplatePackage? _extPkg;
    private WriteableBitmap? _bmp;
    private RgbaBuffer? _promo;
    private int _promoDpi = 600;
    private string _promoTemplateId = "promo";
    private int _sourceMainRevision;
    private int _renderedSettingsVersion = -1;
    private bool _suppressRender;
    private bool _exporting;
    private volatile bool _detached;
    private int _renderRev;
    private readonly global::Avalonia.Threading.DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(32) };

    private readonly Border _toolbar = new() { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 8) };
    private readonly Border _bgSwatch = new() { Width = 24, Height = 24, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Cursor = new global::Avalonia.Input.Cursor(global::Avalonia.Input.StandardCursorType.Hand) };
    private readonly TextBox _bgBox = new() { Width = 90, MaxLength = 7, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), FontSize = 11.5 };
    private readonly Slider _pass2Opacity = new() { Minimum = 0.1, Maximum = 1.0, Width = 120, Value = 0.7 };
    private TextBox _opacityBox = null!;
    private readonly StackPanel _pass2Group = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _holeBox = new();
    private readonly Button _refreshBtn = new();
    private readonly Button _exportBtn = new() { IsEnabled = false };
    private readonly TextBlock _bgLabel = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _pass2Label = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _stageFrame = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };

    public string CommittedBgColor => _settings.BgColor;
    public float SelectedPass2Opacity => _settings.Pass2BgOpacity;
    public bool SelectedNameplateHole => _settings.NameplateHasHole;
    public PromoSettingsSnapshot CurrentSettings => _settings.Snapshot;
    public bool HasInvalidBgDraft => _settings.HasInvalidBgDraft;
    public bool IsRenderedForCurrentSettings => _promo is not null && _settings.CanCommitExport(_renderedSettingsVersion);
    public Func<string, int, bool>? CanCommitExport { get; set; }
    public event Action? SettingsChanged;

    public PromoView(RenderService renderer, string assets, SwatchStore swatches, PromoSettingsState settings, UiTheme theme, bool english)
    {
        _renderer = renderer;
        _assets = assets;
        _swatches = swatches;
        _settings = settings;
        _theme = theme;
        _english = english;

        _bgBox.Text = CommittedBgColor;
        _pass2Group.Children.Add(_pass2Label);
        _opacityBox = UiTheme.CreateEditableSliderBox(_pass2Opacity, v => $"{Math.Round(v * 100):0}%", displayScale: 100.0, width: 48, fontSize: 11);
        UiTheme.StyleSliderBox(_opacityBox, theme);
        _pass2Group.Children.Add(_opacityBox);
        _pass2Group.Children.Add(_pass2Opacity);

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var preset in new[] { "#282828", "#111318", "#e8ecf2", "#dce16a" })
        {
            string captured = preset;
            var pb = new Button
            {
                Width = 22,
                Height = 22,
                Background = Brush.Parse(preset),
                BorderBrush = Brush.Parse("#66ffffff"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(0)
            };
            ToolTip.SetTip(pb, preset);
            pb.Click += (_, _) => _bgBox.Text = captured;
            presets.Children.Add(pb);
        }

        var bar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(_bgLabel);
        bar.Children.Add(_bgSwatch);
        bar.Children.Add(_bgBox);
        bar.Children.Add(presets);
        bar.Children.Add(_pass2Group);
        bar.Children.Add(_holeBox);
        bar.Children.Add(_refreshBtn);
        bar.Children.Add(_exportBtn);
        bar.Children.Add(_status);
        _toolbar.Child = bar;

        _stageFrame.Child = _preview;
        var stage = new Grid { Margin = new Thickness(20) };
        stage.Children.Add(_stageFrame);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(_toolbar);
        Grid.SetRow(stage, 1);
        root.Children.Add(stage);
        Content = root;

        _bgSwatch.PointerPressed += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var picker = new PsColorPickerWindow(CommittedBgColor, _swatches, _theme, _english);
            if (await picker.ShowDialog<bool?>(owner) == true && picker.SelectedHex is { } hex)
                _bgBox.Text = hex;
        };

        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = RenderAsync();
        };

        _bgBox.TextChanged += (_, _) =>
        {
            UiTheme.UpdateSwatch(_bgSwatch, _bgBox.Text, CommittedBgColor);
            if (_suppressRender) return;
            if (_settings.TrySetBgDraft(_bgBox.Text, out bool changed))
            {
                if (changed) SettingsChanged?.Invoke();
                ScheduleRender();
            }
            else
            {
                Interlocked.Increment(ref _renderRev);
                _debounce.Stop();
                _promo = null;
                _renderedSettingsVersion = -1;
                _exportBtn.IsEnabled = false;
                _status.Text = I18n.T(_english, "请输入有效色值 (#RRGGBB)", "Invalid hex (#RRGGBB)");
            }
        };
        _pass2Opacity.ValueChanged += (_, _) =>
        {
            if (_suppressRender) return;
            if (_settings.SetPass2Opacity((float)_pass2Opacity.Value, out bool changed) && changed)
                SettingsChanged?.Invoke();
            ScheduleRender();
        };
        _holeBox.IsCheckedChanged += (_, _) =>
        {
            if (_suppressRender) return;
            if (_settings.SetNameplateHole(_holeBox.IsChecked == true, out bool changed) && changed)
                SettingsChanged?.Invoke();
            ScheduleRender();
        };
        _refreshBtn.Click += (_, _) => _ = RenderAsync();
        _exportBtn.Click += async (_, _) => await ExportAsync();
        DetachedFromVisualTree += (_, _) =>
        {
            _detached = true;
            Interlocked.Increment(ref _renderRev);
            _debounce.Stop();
            DisposeBitmap();
        };
        AttachedToVisualTree += (_, _) => _detached = false;

        ApplyThemeAndLanguage(theme, english);
    }

    public void ApplyThemeAndLanguage(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;
        _toolbar.Background = theme.Panel;
        _toolbar.BorderBrush = theme.Border;
        _bgLabel.Foreground = theme.Muted;
        _bgLabel.Text = I18n.T(english, "背景色：", "BG:");
        _pass2Label.Foreground = theme.Muted;
        _pass2Label.Text = I18n.T(english, "背面透图：", "Back BG:");
        _holeBox.Foreground = theme.Text;
        _holeBox.Content = I18n.T(english, "铭牌挂孔", "Nameplate Hole");
        _refreshBtn.Content = I18n.T(english, "刷新", "Refresh");
        _exportBtn.Content = I18n.T(english, "导出宣传拼版 PNG", "Export Promo PNG");
        _status.Foreground = theme.Muted;
        _bgSwatch.BorderBrush = theme.Border;
        UiTheme.UpdateSwatch(_bgSwatch, _bgBox.Text, "#282828");
        UiTheme.StyleSliderBox(_opacityBox, theme);
        UiTheme.StyleButton(_refreshBtn, theme.PanelAlt, theme.Text, theme.Border, fontSize: 11.5, padding: new Thickness(10, 4));
        UiTheme.StyleButton(_exportBtn, theme.Accent, theme.AccentInk, theme.Accent, fontSize: 11.5, weight: FontWeight.Bold, padding: new Thickness(12, 4));
        _stageFrame.Background = theme.Checkerboard;
        _stageFrame.BorderBrush = theme.Border;
        _stageFrame.BoxShadow = UiTheme.MakeShadow(theme.ShadowColor);
    }

    public void InvalidateResult(string? message = null)
    {
        Interlocked.Increment(ref _renderRev);
        _debounce.Stop();
        _doc = null;
        _result = null;
        _extPkg = null;
        _promo = null;
        _renderedSettingsVersion = -1;
        _exportBtn.IsEnabled = false;
        if (!string.IsNullOrWhiteSpace(message))
            _status.Text = message;
    }

    public void SetSource(DocumentSnapshot? doc, RenderResult? result, AkmtTemplatePackage? extPkg, string promoBg, float pass2Opacity, bool nameplateHole, int mainRevision = 0)
    {
        _doc = doc;
        _result = result;
        _extPkg = extPkg;
        _sourceMainRevision = mainRevision;
        _suppressRender = true;
        try
        {
            var synced = _settings.ApplyExternal(promoBg, pass2Opacity, nameplateHole);
            _bgBox.Text = synced.BgColor;
            UiTheme.UpdateSwatch(_bgSwatch, synced.BgColor, "#282828");
            _pass2Opacity.Value = synced.Pass2BgOpacity;
            _holeBox.IsChecked = synced.NameplateHasHole;
        }
        finally
        {
            _suppressRender = false;
        }
        bool isPass2 = result?.Template.Id is "pass2" or "endfield" or "as25"
            || extPkg?.Manifest.Promo?.BackBackgroundPassThrough == true;
        _pass2Group.IsVisible = isPass2;
        _holeBox.IsVisible = result?.Template.Id == "nameplate";
        _ = RenderAsync();
    }

    private void ScheduleRender()
    {
        if (_detached) return;
        // Bump generation immediately on any control edit so in-flight exports cannot commit stale settings during debounce!
        Interlocked.Increment(ref _renderRev);
        _promo = null;
        _renderedSettingsVersion = -1;
        _exportBtn.IsEnabled = false;
        _debounce.Stop();
        _debounce.Start();
    }

    public void RenderNow() => _ = RenderAsync();

    private async Task RenderAsync()
    {
        int rev = Interlocked.Increment(ref _renderRev);
        var doc = _doc;
        var result = _result;
        var extPkg = _extPkg;
        if (_detached || doc is null || result is null)
        {
            _promo = null;
            _renderedSettingsVersion = -1;
            _exportBtn.IsEnabled = false;
            return;
        }
        if (_settings.HasInvalidBgDraft || SwatchStore.Normalize(_bgBox.Text) is null)
        {
            _promo = null;
            _renderedSettingsVersion = -1;
            _exportBtn.IsEnabled = false;
            _status.Text = I18n.T(_english, "请输入有效色值 (#RRGGBB)", "Invalid hex (#RRGGBB)");
            return;
        }

        var settingsSnap = _settings.Snapshot;
        _exportBtn.IsEnabled = false;
        _status.Text = I18n.T(_english, "正在生成宣传拼版…", "Rendering promo sheet…");
        try
        {
            var effective = doc with
            {
                PromoBgColor = settingsSnap.BgColor,
                Pass2BgOpacity = settingsSnap.Pass2BgOpacity,
                NameplateHasHole = settingsSnap.NameplateHasHole
            };
            var promo = await Task.Run(() => _renderer.RenderPromo(effective, result, _assets, extPkg));
            if (_detached || rev != Volatile.Read(ref _renderRev) || !_settings.CanCommitExport(settingsSnap.Version))
                return;

            var next = new WriteableBitmap(new PixelSize(promo.Width, promo.Height), new Vector(96, 96),
                PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            try
            {
                using var lk = next.Lock();
                int stride = promo.Width * 4;
                for (int y = 0; y < promo.Height; y++)
                    Marshal.Copy(promo.Pixels, y * stride, lk.Address + y * lk.RowBytes, stride);
            }
            catch
            {
                next.Dispose();
                throw;
            }
            _promo = promo;
            _renderedSettingsVersion = settingsSnap.Version;
            _promoDpi = result.Template.Dpi;
            _promoTemplateId = result.Template.Id;
            var old = _bmp;
            _bmp = next;
            _preview.Source = next;
            old?.Dispose();
            _exportBtn.IsEnabled = !_exporting;
            _status.Text = $"{promo.Width} × {promo.Height} px · {_promoDpi} DPI";
        }
        catch (Exception ex)
        {
            if (_detached || rev != Volatile.Read(ref _renderRev)) return;
            _promo = null;
            _renderedSettingsVersion = -1;
            _exportBtn.IsEnabled = false;
            _status.Text = ex.GetBaseException().Message;
        }
    }

    private async Task ExportAsync()
    {
        if (_exporting || _promo is null || !_settings.CanCommitExport(_renderedSettingsVersion)) return;
        string tplId = _promoTemplateId;
        int mainRev = _sourceMainRevision;
        if (!(CanCommitExport?.Invoke(tplId, mainRev) ?? true)) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _exporting = true;
        var snap = _promo;
        int dpi = _promoDpi;
        int snapRev = Volatile.Read(ref _renderRev);
        int snapSettingsVer = _renderedSettingsVersion;
        var guard = CanCommitExport;
        bool IsStillValid() => !_detached
            && _settings.CanCommitExport(snapSettingsVer)
            && snapRev == Volatile.Read(ref _renderRev)
            && (guard?.Invoke(tplId, mainRev) ?? true);
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = I18n.T(_english, "导出宣传拼版 PNG", "Export Promo PNG"),
                SuggestedFileName = $"{tplId.Replace(':', '_')}-promo",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
                ShowOverwritePrompt = true
            });
            if (file is null) return;
            using var sf = file;
            if (!IsStillValid() || _promo is null)
            {
                _status.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
                return;
            }
            byte[] encoded = await Task.Run(() =>
            {
                using var ms = new MemoryStream();
                PngExport.Write(ms, snap, dpi);
                return ms.ToArray();
            });
            if (!IsStillValid() || _promo is null)
            {
                _status.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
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
                    _status.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
                    return;
                }
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(encoded);
            }
            if (snapRev == Volatile.Read(ref _renderRev))
                _status.Text = I18n.T(_english, $"已导出 {sf.Name}", $"Exported {sf.Name}");
        }
        catch (OperationCanceledException)
        {
            _status.Text = I18n.T(_english, "源图或当前文档状态已变更，已取消导出", "Source or document changed; export canceled");
        }
        catch (Exception ex) { _status.Text = ex.GetBaseException().Message; }
        finally { _exporting = false; _exportBtn.IsEnabled = _promo is not null && (CanCommitExport?.Invoke(_promoTemplateId, _sourceMainRevision) ?? true); }
    }

    private void DisposeBitmap()
    {
        _preview.Source = null;
        _bmp?.Dispose();
        _bmp = null;
    }
}
