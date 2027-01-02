using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed record CutoutReplacement(ImmutableMediaBytes Bytes, int Width, int Height);

internal sealed partial class CutoutStudioView : UserControl
{
    private const int InteractiveProxyMaxEdge = 2560;
    private readonly int _docW;
    private readonly int _docH;
    private readonly PreviewPortraitPlacement _placement;
    private readonly bool _hasBackground;
    private readonly Func<bool, string> _templateLabel;
    private readonly IStorageProvider _storage;
    private readonly Action<Func<bool, string>> _status;
    private CutoutCanvasControl _canvas;
    private sealed record OriginalDraft(CutoutCanvasControl Canvas, string Name, string? Path,
        ImmutableMediaBytes Bytes, bool ApplyLevels, bool WasReplaced, float AspectX, float AspectY);
    private OriginalDraft? _original;
    public bool HasOriginalDraft => _original is not null;
    public bool IsBusy => _busy || _loadingSource;
    private readonly Grid _stage = new();
    private readonly List<Action> _refresh = [];
    private StackPanel _shapeRows = new() { Spacing = 4 };
    private PortraitMaskShape[] _shownShapes = [];
    private int _shownActive = -2;
    private UiTheme _theme;
    private bool _english;
    private bool _sync;
    private bool _busy;
    private bool _loadingSource;
    private bool _disposed;
    private bool _sourceReplaced;
    private bool _sourceInitialized;
    private bool _initialLoadFailed;
    private bool _applyCommitted;
    private string? _sourceToken;
    private string _fileName;

    // Initial state snapshot for dirty tracking (Item 01)
    private readonly PortraitMask? _initialMask;
    private readonly PortraitCrop? _initialCrop;
    private readonly int _initialBaseMode;

    // Source backing for full-resolution bake/trim/export without holding 350+ MiB during interactive editing (Item 06)
    private string? _fullSourcePath;
    private ImmutableMediaBytes _fullSourceBytes = ImmutableMediaBytes.Empty;
    private bool _fullSourceApplyLevels;
    private int _fullSourceAlphaBlack = 175;
    private int _fullSourceAlphaWhite = 241;
    private float _fullSourceAlphaGamma = 1f;
    private int _sourceLoadRev;
    private CancellationTokenSource? _loadCts;

    public CutoutSessionBinding SessionBinding { get; }
    public bool IsSourceReplaced => _sourceReplaced;
    public bool IsLoadingSource => _loadingSource;
    public bool IsSourceInitialized => _sourceInitialized;
    public bool InitialLoadFailed => _initialLoadFailed;

    public bool HasUnsavedChanges => !_applyCommitted && _sourceInitialized && (
        _sourceReplaced
        || _canvas.Crop != _initialCrop
        || _canvas.HasDraft
        || _canvas.IsTransforming
        || _canvas.Transform != InitialTransform
        || MaskModified);

    private bool MaskModified => _canvas.BaseMode != _initialBaseMode
        || _canvas.Invert != (_initialMask?.Invert ?? false)
        || MathF.Abs(_canvas.Feather - (_initialMask?.FeatherPx ?? 0f)) > 0.001f
        || !ShapesEqual(_canvas.Shapes, _initialMask?.Shapes);

    public event Func<PortraitMask?, float?, float?, float?, CutoutReplacement?, PortraitCrop?, bool>? MaskApplied;
    public event Func<byte[], byte[]?, string, bool, bool>? CutoutBakedApplied;

    public CutoutStudioView(string templateId, int docW, int docH, DocumentSnapshot document, bool english,
        PreviewSandwich? reference, UiTheme theme, bool hasBackground, Func<bool, string> templateLabel,
        IStorageProvider storage, Action<Func<bool, string>> status, RenderService renderer, CutoutSessionBinding? sessionBinding = null,
        CanvasSnapSettings? snapping = null)
    {
        _docW = docW;
        _docH = docH;
        _theme = theme;
        _english = english;
        _hasBackground = hasBackground;
        _templateLabel = templateLabel;
        _storage = storage;
        _status = status;
        SessionBinding = sessionBinding ?? new CutoutSessionBinding(templateId, document.PortraitRevision, 0,
            document.PortraitFilePath, document.PortraitAsset.Length);
        _placement = reference?.Placement ?? new PreviewPortraitPlacement(templateId, docW, docH);
        if (document.PortraitCanvasAligned) _placement = _placement.CanvasAligned();
        _fileName = Path.GetFileName(document.PortraitFilePath) ?? "portrait.png";
        _canvas = new(docW, docH, ComputePlacement)
        {
            ClipToBounds = true, Focusable = true, Snapping = snapping ?? new(),
            Rotation = document.PortraitRotationDeg, FlipH = document.PortraitFlipH, FlipV = document.PortraitFlipV
        };
        InitialTransform = new(document.PortraitScale, document.PortraitX, document.PortraitY);
        AspectX = document.PortraitScaleX;
        AspectY = document.PortraitScaleY;
        if (reference is not null)
        {
            _canvas.ReferenceUnderlay = AsImage(reference.Underlay);
            _canvas.ReferenceOverlay = AsImage(reference.Overlay);
        }

        if (templateId == "nameplate" && !document.PortraitCanvasAligned)
            _canvas.DefaultFrame = new(docW * PortraitPlacement.NameplateFrameLeft, 0,
                docW * PortraitPlacement.NameplateFrameRight, docH);
        _initialMask = document.PortraitMask;
        _initialCrop = document.PortraitCrop;
        _initialBaseMode = _initialMask?.StartOpaque == true ? 1
            : _canvas.DefaultFrame.HasValue && (_initialMask is null || _initialMask.UseDefaultFrame) ? 2 : 0;

        try
        {
            WireCanvas();
            AddHandler(PointerReleasedEvent, (_, _) => _canvas.EndSliderEdit(),
                global::Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            DragDrop.SetAllowDrop(_stage, true);
            _stage.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = !_busy && !_loadingSource && e.DataTransfer.TryGetFiles()?.Any(f => IsSupported(f.Name)) == true
                    ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            });
            _stage.AddHandler(DragDrop.DropEvent, async (_, e) =>
            {
                e.Handled = true;
                var file = e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().FirstOrDefault(f => IsSupported(f.Name));
                if (file is not null) await LoadAsync(file);
            });
            BuildLayout();
            if (document.HasPortrait)
                InitialLoad = LoadInitialSourceAsync(document, _initialMask, _initialBaseMode, renderer);
        }
        catch
        {
            _canvas.Dispose();
            throw;
        }
    }

    private static bool ShapesEqual(IReadOnlyList<PortraitMaskShape> a, IReadOnlyList<PortraitMaskShape>? b)
    {
        int countB = b?.Count ?? 0;
        if (a.Count != countB) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var sa = a[i];
            var sb = b![i];
            if (sa.Operation != sb.Operation || sa.Closed != sb.Closed || sa.Points.Count != sb.Points.Count ||
                sa.Hidden != sb.Hidden || sa.Locked != sb.Locked || sa.Name != sb.Name)
                return false;
            for (int j = 0; j < sa.Points.Count; j++)
                if (sa.Points[j] != sb.Points[j]) return false;
        }
        return true;
    }

    private async Task LoadInitialSourceAsync(DocumentSnapshot document, PortraitMask? mask, int baseMode, RenderService renderer)
    {
        int rev = ++_sourceLoadRev;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;

        _loadingSource = true;
        _initialLoadFailed = false;
        _sourceToken = document.ExpectedPortraitToken;
        _fullSourcePath = document.PortraitAsset.IsEmpty ? document.PortraitFilePath : null;
        _fullSourceBytes = document.PortraitAsset;
        _fullSourceApplyLevels = document.PortraitAlphaLevelsEnabled;
        _fullSourceAlphaBlack = document.PortraitAlphaBlack;
        _fullSourceAlphaWhite = document.PortraitAlphaWhite;
        _fullSourceAlphaGamma = document.PortraitAlphaGamma;
        Refresh();

        List<SKBitmap>? mips = null;
        try
        {
            var decoded = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var (proxy, natW, natH) = renderer.CopyPortraitForEditing(document, InteractiveProxyMaxEdge);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    if (document.PortraitAlphaLevelsEnabled)
                        BitmapDecodeCache.ApplyAlphaLevelsLut(proxy, document.PortraitAlphaBlack,
                            document.PortraitAlphaWhite, document.PortraitAlphaGamma);
                    var builtMips = CutoutCanvasControl.BuildMipPyramid(proxy, ct);
                    return (Mips: builtMips, NatW: natW, NatH: natH);
                }
                catch
                {
                    proxy.Dispose();
                    throw;
                }
            }, ct);
            mips = decoded.Mips;
            if (_disposed || rev != _sourceLoadRev || ct.IsCancellationRequested)
            {
                DisposeBitmaps(mips);
                return;
            }
            _canvas.SetSourceWithMips(mips, decoded.NatW, decoded.NatH, InitialTransform, mask, baseMode, _initialCrop);
            ConfigureDetail();
            if (_pendingEnvironment != null) _canvas.UseEnvironment(_pendingEnvironment);
            _sourceInitialized = true;
            _initialLoadFailed = false;
            mips = null; // Ownership transferred to canvas
        }
        catch (OperationCanceledException)
        {
            DisposeBitmaps(mips);
        }
        catch (Exception ex)
        {
            DisposeBitmaps(mips);
            if (!_disposed && rev == _sourceLoadRev)
            {
                if (!_sourceInitialized) _initialLoadFailed = true;
                Report(ex);
            }
        }
        finally
        {
            if (rev == _sourceLoadRev)
            {
                _loadingSource = false;
                if (!_disposed) Refresh();
            }
            if (_disposed && !_busy) _canvas.Dispose();
        }
    }

    private static void DisposeBitmaps(List<SKBitmap>? list)
    {
        if (list is null) return;
        foreach (var b in list) b.Dispose();
    }

    private CutoutTransform InitialTransform { get; }
    private float AspectX { get; set; }
    private float AspectY { get; set; }
    private TextBlock? _zoom;

    public void ApplyTheme(UiTheme theme) { _theme = theme; BuildLayout(); }
    public void ApplyLanguage(bool english) { _english = english; BuildLayout(); }
    public bool HandleKeyDown(KeyEventArgs e) => !IsBusy && _canvas.HandleKeyDown(e);
    public bool HandleKeyUp(KeyEventArgs e) => _canvas.HandleKeyUp(e);
    public void Deactivate() => _canvas.Deactivate();

    public void DisposePortrait()
    {
        _disposed = true;
        _sourceLoadRev++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _canvas.Deactivate();
        _original?.Canvas.Dispose();
        _original = null;
        if (!_busy) _canvas.Dispose();
    }

    private string T(string zh, string en) => I18n.T(_english, zh, en);
    private void Notify(string zh, string en) => _status(english => I18n.T(english, zh, en));
    private static SKImage AsImage(RgbaBuffer pixels) => SKImage.FromPixelCopy(
        new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), pixels.Pixels);

    private SKRect ComputePlacement(CutoutTransform transform)
    {
        if (_canvas.Source is not { } source) return SKRect.Empty;
        int wNat = _canvas.NaturalWidth > 0 ? _canvas.NaturalWidth : source.Width;
        int hNat = _canvas.NaturalHeight > 0 ? _canvas.NaturalHeight : source.Height;
        if (_sourceReplaced)
        {
            float scale = _docH / (float)hNat * transform.Scale;
            float w = wNat * scale, h = hNat * scale;
            return SKRect.Create((_docW - w) / 2 + transform.X, (_docH - h) / 2 + transform.Y, w, h);
        }
        var (x, y, width, height) = _placement.ComputeRect(wNat, hNat,
            transform.Scale, transform.X, transform.Y, AspectX, AspectY);
        return SKRect.Create(x, y, width, height);
    }

    internal Control Toolbar { get; private set; } = null!;

    private void BuildLayout()
    {
        _refresh.Clear();
        _shownActive = -2;
        _canvas.ApplyTheme(_theme);
        Background = _theme.Bg;
        if (_stage.Parent is Border oldStage) oldStage.Child = null;
        _shapeRows = new StackPanel { Spacing = 4 };
        var root = new Grid { RowDefinitions = new("Auto,*"), Margin = new Thickness(8), RowSpacing = 8 };
        Toolbar = Panel(BuildToolbar());
        root.Children.Add(Toolbar);
        var body = new Grid { ColumnDefinitions = new("*,296"), ColumnSpacing = 8 };
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        BuildStage();
        body.Children.Add(new Border
        {
            Child = _stage, Background = _theme.StageBg, BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1), CornerRadius = _theme.FrameRadius(UiMetrics.Card), ClipToBounds = true
        });
        var inspector = BuildInspector();
        var scroll = new WheelScrollViewer { Content = inspector, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var column = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 6 };
        column.Children.Add(scroll);
        Grid.SetRow(_outputSection,1);
        column.Children.Add(_outputSection);
        var sidebar = Panel(column);
        Grid.SetColumn(sidebar, 1);
        body.Children.Add(sidebar);
        _studioBody = body;
        _studioInspector = sidebar;
        SetInspectorVisible(_inspectorVisible);
        Content = root;
        Refresh();
    }

    private Border Panel(Control child) => new()
    {
        Child = child, Background = _theme.Panel, BorderBrush = _theme.Border, BorderThickness = new Thickness(1),
        CornerRadius = _theme.FrameRadius(UiMetrics.Card), Padding = new Thickness(8)
    };

    private Control BuildToolbar()
    {
        var left = new WrapPanel();
        var right = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        left.Children.Add(Button(() => _canvas.Source is null ? T("上传图片 / PSD", "Upload Image / PSD")
            : T("更换图片 / PSD", "Replace Image / PSD"), async () => await PickAsync(), primary: true));
        if (_original is { } original)
        {
            var restore = Button(() => T("恢复原草稿", "Restore Original"), async () => await RestoreOriginalAsync());
            ToolTip.SetTip(restore, original.Name);
            left.Children.Add(restore);
        }
        var tools = new[] { T("移动 (V)", "Move (V)"), T("钢笔 (P)", "Pen (P)"), T("锚点 (A)", "Anchor (A)"), T("抓手 (H)", "Hand (H)") };
        WorkbenchIcon[] toolIcons = [WorkbenchIcon.Move, WorkbenchIcon.Pen, WorkbenchIcon.Anchor, WorkbenchIcon.Hand];
        left.Children.Add(Segment(tools.Select((label, i) =>
        {
            var b = Button(() => label, () => _canvas.SetTool((CutoutTool)i),
                selected: () => !SpecialTool && (int)_canvas.Tool == i, icon: toolIcons[i]);
            ToolTip.SetTip(b,label + Environment.NewLine + ToolHint((CutoutTool)i));
            return b;
        }).ToArray()));
        var transform = Button(() => _canvas.IsTransforming ? T("自由变换中", "Transforming") : T("自由变换 (T)", "Free Transform (T)"),
            _canvas.ToggleTransform, HasSource, selected: () => _canvas.IsTransforming);
        ToolTip.SetTip(transform,T("T · 拖动控制柄变换，Alt 居中，Enter 确定，Esc 取消","T · Drag handles, Alt centers, Enter confirms, Esc cancels"));
        left.Children.Add(Segment(transform,
            Button(() => "✕", () => _canvas.FinishTransform(false), visible: () => _canvas.IsTransforming),
            Button(() => T("✓ 确定", "✓ Confirm"), () => _canvas.FinishTransform(true), visible: () => _canvas.IsTransforming)));
        left.Children.Add(CropTools());
        left.Children.Add(Segment(Ops().Select((label, i) =>
        {
            var op = Button(() => label, () =>
            {
                if (_canvas.Tool != CutoutTool.Pen || SpecialTool) _canvas.SetTool(CutoutTool.Pen);
                _canvas.SetOperation((PortraitMaskOperation)i);
            }, selected: () => PathTool && _canvas.Tool == CutoutTool.Pen && (int)_canvas.Operation == i,
                dot: _theme.Editor.Operations[i]);
            ToolTip.SetTip(op,T("钢笔路径运算 · ","Pen path operation · ") + label);
            return op;
        }).ToArray()));

        _zoom = Label("", muted: true);
        _theme.StyleReadout(_zoom);
        _zoom.Margin = new Thickness(6, 0);
        _zoom.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(Button(() => "−", () => _canvas.ZoomTo(_canvas.CamScale/1.2), HasSource));
        right.Children.Add(MenuButton("%", ShowZoom));
        right.Children.Add(_zoom);
        right.Children.Add(Button(() => "+", () => _canvas.ZoomTo(_canvas.CamScale*1.2), HasSource));
        right.Children.Add(Button(() => T("模板参考", "Template Reference"),
            () => _canvas.SetReference(!_canvas.ReferenceEnabled, _canvas.ReferenceOpacity),
            () => _canvas.ReferenceOverlay is not null && !_canvas.Inspecting && !_canvas.IsCropping,
            selected: () => _canvas.ReferenceEnabled && !_canvas.Inspecting && !_canvas.IsCropping));
        var snap = Button(() => CanvasInput.SnapLabel(_canvas.Snapping, _english), () => { },
            selected: () => _canvas.Snapping.Enabled);
        snap.Click += (_, _) => CanvasInput.ShowSnapOptions(snap, _canvas.Snapping, _english, Refresh);
        right.Children.Add(snap);
        right.Children.Add(Button(() => T("标尺/基准线", "Rulers / Guides"), _canvas.ToggleRulers,
            selected: () => _canvas.ShowRulers));
        right.Children.Add(MenuButton(T("管理线 ▾", "Guides ▾"), b => _canvas.ManageGuides(b, _english)));
        right.Children.Add(Button(() => T("清除基准线", "Clear Guides"), _canvas.ClearGuides, () => !_canvas.GuideOptions.Locked, visible: () => _canvas.HasGuides));
        right.Children.Add(Button(() => T("适应", "Fit"), _canvas.FitViewport, HasSource));
        right.Children.Add(Segment(Button(() => T("撤销", "Undo"), _canvas.Undo, () => _canvas.CanUndo),
            Button(() => T("重做", "Redo"), _canvas.Redo, () => _canvas.CanRedo)));
        right.Children.Add(MenuButton(T("历史 ▾", "History ▾"), b => _canvas.History(b, _english)));
        var previews = new[] { T("红膜", "Overlay"), T("人物层", "Character"), T("背景层", "Background"),
            T("黑白蒙版","Mask"), T("滑动对比","Compare") };
        right.Children.Add(Segment(previews.Select((label, i) =>
        {
            var b = Button(() => label, () => _canvas.SetPreview((CutoutPreview)i), HasSource,
                selected: () => !_canvas.IsCropping && (int)_canvas.Preview == i);
            ToolTip.SetTip(b,label + T(" · 按住 Q 查看原图"," · Hold Q for the original"));
            return b;
        }).ToArray()));
        right.Children.Add(MenuButton(T("底色 ▾", "Matte ▾"), ShowBackdrop));
        right.Children.Add(MenuButton(T("视图 ▾","View ▾"), ShowStudioOptions));
        right.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel { Spacing = 3, Children = { left, right } };
    }

    private void BuildStage()
    {
        _stage.Children.Clear();
        _stage.Children.Add(_canvas);
        var drop = Button(() => T("拖入或点击上传原图 / PSD 开始抠图", "Drop or click to upload an image / PSD"),
            async () => await PickAsync(), primary: true);
        drop.HorizontalAlignment = HorizontalAlignment.Center;
        var empty = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(24), Background = _theme.DropzoneBg, CornerRadius = _theme.FrameRadius(UiMetrics.StudioDrop),
            BorderBrush = _theme.DropzoneBorder, BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 8, Margin = new Thickness(12),
                Children =
                {
                    drop,
                    Label(T($"当前目标画布：{_templateLabel(false)}（{_docW} × {_docH} px）· 高分辨率图自动重采样",
                        $"Target canvas: {_templateLabel(true)} ({_docW} × {_docH} px) · High-resolution resampling"), muted: true)
                }
            }
        };
        var hint = Label("", muted: true);
        empty.PointerPressed += async (_, e) =>
        {
            if (_busy || !e.GetCurrentPoint(empty).Properties.IsLeftButtonPressed
                || e.Source is Button || e.Source is Control child && child.GetVisualAncestors().Contains(drop)) return;
            e.Handled = true;
            await PickAsync();
        };
        var hintPill = Panel(hint);
        if (_theme.IsIndustrial)
        {
            hintPill.BorderThickness = new(3, 1, 1, 1);
            hintPill.BorderBrush = _theme.AccentTintBorder;
            hint.Foreground = _theme.Text;
        }
        hintPill.IsHitTestVisible = false;
        hintPill.HorizontalAlignment = HorizontalAlignment.Center;
        hintPill.VerticalAlignment = VerticalAlignment.Bottom;
        hintPill.Margin = new Thickness(12, 0, 12, 12);
        var loadingLabel = Label("", bold: true);
        loadingLabel.HorizontalAlignment = HorizontalAlignment.Center;
        var loadingOverlay = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = _theme.Panel,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = _theme.FrameRadius(UiMetrics.Panel),
            Padding = new Thickness(18, 12),
            IsVisible = false,
            Child = loadingLabel
        };
        _stage.Children.Add(empty);
        _stage.Children.Add(loadingOverlay);
        _stage.Children.Add(hintPill);
        InstallMap();
        _refresh.Add(() =>
        {
            loadingOverlay.IsVisible = _loadingSource;
            loadingLabel.Text = T("正在后台解码原图并生成代理…", "Decoding source & building preview proxy…");
            empty.IsVisible = !HasSource() && !_loadingSource;
            hintPill.IsVisible = HasSource() && !_loadingSource && _showHints;
            hint.Text = CurrentHint();
        });
    }

    private Control BuildInspector()
    {
        var source = Label("", muted: true);
        var templateLine = _theme.IsIndustrial ? T("模板  ", "Template  ") + _templateLabel(_english) + "\n" : "";
        _refresh.Add(() => source.Text = templateLine + (_canvas.Source is not null
            ? T($"{(_original == null ? "原图" : "试用图")} {_canvas.NaturalWidth} × {_canvas.NaturalHeight} px", $"{(_original == null ? "Source" : "Trial")} {_canvas.NaturalWidth} × {_canvas.NaturalHeight} px") + "\n"
            : _loadingSource ? T("正在加载原图…\n", "Loading source…\n") : "") + T($"目标 {_docW} × {_docH} px · 600 DPI", $"Target {_docW} × {_docH} px · 600 DPI"));
        var x = Number(() => _canvas.Transform.X, value => _canvas.SetTransform(_canvas.Transform with { X = value }));
        var y = Number(() => _canvas.Transform.Y, value => _canvas.SetTransform(_canvas.Transform with { Y = value }));
        var compositionTitle = _theme.IsIndustrial ? T("画布构图与重采样", "Composition & Resampling")
            : T($"画布构图与重采样（{_templateLabel(false)}）", $"Composition & Resampling ({_templateLabel(true)})");
        var composition = Section(1, "CANVAS TRANSFORM", compositionTitle,
            TrialImages(), source,
            NumericSlider(T("原图缩放", "Source Scale"), CutoutTransform.MinScale * 100, CutoutTransform.MaxScale * 100, () => _canvas.Transform.Scale * 100,
                v => _canvas.SetTransform(_canvas.Transform with { Scale = v / 100 }), "%"),
            Pair(Field(T("X 偏移", "X Offset"), x), Field(T("Y 偏移", "Y Offset"), y)),
            Button(() => T("重置构图（保留裁切）", "Reset Placement (Keep Crop)"), () => _canvas.SetTransform(
                _sourceReplaced ? new(1, 0, 0) : InitialTransform), HasSource));

        var reference = Section(2, "REFERENCE OVERLAY", T("模板图层参考预览", "Template Layer Reference"),
            Check(T("模板图层参考预览", "Show Template Layers"), () => _canvas.ReferenceEnabled,
                v => _canvas.SetReference(v, _canvas.ReferenceOpacity), () => _canvas.ReferenceOverlay is not null && !_canvas.Inspecting && !_canvas.IsCropping),
            NumericSlider(T("参考层不透明度", "Reference Opacity"), 15, 100, () => _canvas.ReferenceOpacity * 100,
                v => _canvas.SetReference(_canvas.ReferenceEnabled, v / 100), "%", () => _canvas.ReferenceOverlay is not null && !_canvas.Inspecting && !_canvas.IsCropping));

        var baseMode = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _refresh.Add(() =>
        {
            bool frame = _canvas.DefaultFrame.HasValue;
            if (baseMode.ItemCount != (frame ? 3 : 2))
                baseMode.ItemsSource = frame ? new[] { T("空白", "Empty"), T("全图", "Full Image"), T("默认框", "Default Frame") }
                    : new[] { T("空白", "Empty"), T("全图", "Full Image") };
            baseMode.SelectedIndex = _canvas.BaseMode;
            baseMode.IsEnabled = HasSource() && !_busy;
        });
        baseMode.SelectionChanged += (_, _) =>
        {
            if (!_sync && baseMode.SelectedIndex >= 0)
                _canvas.SetMaskOptions(baseMode.SelectedIndex, _canvas.Invert, _canvas.Feather);
        };
        var mask = Section(3, "MASK SETTINGS", T("蒙版设置", "Mask Settings"), Field(T("基础蒙版", "Mask Base"), baseMode),
            NumericSlider(T("边缘羽化", "Edge Feather"), 0, 24, () => _canvas.Feather,
                v => _canvas.SetMaskOptions(_canvas.BaseMode, _canvas.Invert, v), " px"),
            Check(T("反相选区", "Invert Selection"), () => _canvas.Invert,
                value => _canvas.SetMaskOptions(_canvas.BaseMode, value, _canvas.Feather), HasSource));

        var pathsTitle = Label("", bold: true);
        pathsTitle.VerticalAlignment = VerticalAlignment.Center;
        _refresh.Add(() => pathsTitle.Text = T($"布尔路径（{_canvas.Shapes.Count}）", $"Boolean Paths ({_canvas.Shapes.Count})"));
        var clear = Button(() => T("清空", "Clear"), _canvas.ClearShapes, () => _canvas.Shapes.Count > 0 || _canvas.HasDraft);
        var pathsHeader = new DockPanel();
        if (_theme.IsIndustrial)
        {
            pathsHeader.Margin = new(-7, -7, -7, 0);
            pathsHeader.Background = _theme.TabsBg;
            clear.VerticalAlignment = VerticalAlignment.Center;
            clear.Margin = new(0, 0, 6, 0);
        }
        DockPanel.SetDock(clear, Dock.Right);
        pathsHeader.Children.Add(clear);
        pathsHeader.Children.Add(_theme.IsIndustrial
            ? _theme.InspectorHeading("04", pathsTitle, "BOOLEAN PATHS", 4) : pathsTitle);
        var paths = Panel(new StackPanel { Spacing = 6, Children =
        {
            pathsHeader,
            new WheelScrollViewer { MaxHeight = 210, Content = _shapeRows }
        } });

        var primary = Button(() => _sourceReplaced ? T("应用新立绘和矢量蒙版", "Apply New Portrait & Mask")
            : T("应用矢量蒙版和构图", "Apply Vector Mask & Placement"),
            async () => await ApplyAsync(false), HasSource, primary: true);
        var secondary = Button(() => T("替换立绘和背景…", "Replace Portrait & Background…"),
            async () => await ApplyAsync(true), Exportable, visible: () => _hasBackground);
        var cancel = Button(() => T("返回", "Back"), async () =>
        {
            if (TopLevel.GetTopLevel(this) is MainWindow owner) await owner.LeaveEditorAsync();
        });
        var state = Label("",bold:true);
        _refresh.Add(() =>
        {
            state.Foreground = HasUnsavedChanges ? _theme.Accent : _theme.Muted;
            state.Text = !HasSource() ? T("等待载入立绘","Waiting for an image")
                : _original != null ? T("试用图未应用 · 原草稿已保留","Trial pending · Original kept")
                : _sourceReplaced ? T("新立绘待应用 · 保留背景","New portrait pending · Keep background")
                : HasUnsavedChanges ? T("草稿未应用 · 保留背景","Pending draft · Keep background")
                : T("与主画布同步 · 保留背景","Synced · Keep background");
        });
        _outputSection = Panel(new StackPanel { Spacing = 5, Children = {
            state, primary, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, secondary } },
            Pair(Button(() => T("导出双层 PSD", "Export Two-Layer PSD"), async () => await ExportAsync(true), Exportable),
                Button(() => T("导出人物 PNG", "Export Character PNG"), async () => await ExportAsync(false), Exportable)) } });
        if (_theme.IsIndustrial && _outputSection is Border { Child: Control output } footer)
        {
            footer.Child = null;
            footer.Child = new Grid { Children = { new InspectorTerrain(_theme, 0) { Margin = new(-7) }, output } };
        }
        _refresh.Add(() =>
        {
            ((Border)composition).BorderBrush = !SpecialTool && _canvas.Tool == CutoutTool.Move || _canvas.IsTransforming ? _theme.Accent : _theme.Border;
            paths.BorderBrush = PathTool ? _theme.Accent : _theme.Border;
            ((Border)mask).BorderBrush = _canvas.Preview == CutoutPreview.Mask ? _theme.Accent : _theme.Border;
        });
        return new StackPanel { Spacing = 8, Children = { composition, reference, mask, paths } };
    }

    private Control Section(int index, string caption, string title, params Control[] fields)
    {
        var stack = new StackPanel { Spacing = 7 };
        var heading = Label(title, bold: true);
        if (_theme.IsIndustrial)
        {
            var band = _theme.InspectorHeading(index.ToString("00"), heading, caption, index);
            band.Margin = new(-7, -7, -7, 0);
            stack.Children.Add(band);
        }
        else stack.Children.Add(heading);
        foreach (var field in fields) stack.Children.Add(field);
        return Panel(stack);
    }

    private Control Segment(params Button[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        foreach (var button in buttons) { button.Margin = new Thickness(0); panel.Children.Add(button); }
        return new Border
        {
            Child = panel, BorderBrush = _theme.Border, BorderThickness = new Thickness(1),
            Background = _theme.PanelAlt, CornerRadius = _theme.FrameRadius(UiMetrics.StudioPill), Margin = new Thickness(2),
            Padding = new Thickness(1)
        };
    }

    private static Grid Pair(Control first, Control second)
    {
        var grid = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 4 };
        Grid.SetColumn(second, 1);
        grid.Children.Add(first);
        grid.Children.Add(second);
        return grid;
    }

    private Control Field(string title, Control input) => new StackPanel { Spacing = 3, Children = { Label(title, muted: true), input } };
    private TextBlock Label(string text, bool muted = false, bool bold = false) => new()
    {
        Text = text, Foreground = muted ? _theme.Muted : _theme.Text, FontSize = bold ? UiTypography.Body : UiTypography.Small,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap
    };

    private Button Button(Func<string> label, Action action, Func<bool>? enabled = null, bool primary = false,
        Func<bool>? selected = null, Func<bool>? visible = null, IBrush? dot = null, WorkbenchIcon? icon = null)
    {
        var text = Label("");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (_theme.IsIndustrial && icon is { } glyph)
            // Keep the original tool row height and the canvas fit below it.
            content.Children.Add(new Viewbox { Width = 13, Height = 13, IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center, Child = UiTheme.ToolGlyph(glyph, text) });
        if (dot is not null)
            content.Children.Add(new Border { Width = 6, Height = 6, Background = dot, CornerRadius = UiMetrics.Chip,
                VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(text);
        var button = new Button { Content = content, Margin = new Thickness(2) };
        button.Click += (_, _) => action();
        _refresh.Add(Update);
        return button;

        void Update()
        {
            bool active = selected?.Invoke() == true;
            text.Text = label();
            // The industrial glyph is bound to this label. Inherit the presenter's disabled ink too.
            if (_theme.IsIndustrial) text.ClearValue(TextBlock.ForegroundProperty);
            else text.Foreground = primary ? _theme.AccentInk : active ? _theme.SelectedInk : _theme.Text;
            button.IsEnabled = !IsBusy && (enabled?.Invoke() ?? true);
            button.IsVisible = visible?.Invoke() ?? true;
            _theme.StyleStudioTool(button, primary, active);
        }
    }

    private CheckBox Check(string label, Func<bool> get, Action<bool> set, Func<bool> enabled)
    {
        var box = new CheckBox { Content = label, Foreground = _theme.Text, FontSize = UiTypography.Small };
        _refresh.Add(() => { box.IsChecked = get(); box.IsEnabled = enabled() && !_busy; });
        box.IsCheckedChanged += (_, _) => { if (!_sync) set(box.IsChecked == true); };
        return box;
    }

    private TextBox Number(Func<float> get, Action<float> set, Func<bool>? enabled = null, string suffix = "")
    {
        var box = new TextBox { FontSize = UiTypography.Small, Foreground = _theme.Text, Background = _theme.InputBg,
            BorderBrush = _theme.Border, Padding = new Thickness(5, 3), MinHeight = 25, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        if (_theme.IsIndustrial) box.FontFamily = UiTypography.ColorValue;
        string Format() => get().ToString(suffix.Length == 0 ? "R" : "0.##", CultureInfo.InvariantCulture) + suffix;
        void Commit()
        {
            if (_sync || _busy || _disposed) return;
            string input = (box.Text ?? "").Trim();
            if (suffix.Trim().Length > 0 && input.EndsWith(suffix.Trim(), StringComparison.Ordinal))
                input = input[..^suffix.Trim().Length].TrimEnd();
            if (float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value))
                set(value);
            box.Text = Format();
        }
        _refresh.Add(() =>
        {
            if (!box.IsFocused) box.Text = Format();
            box.IsEnabled = !_busy && (enabled?.Invoke() ?? HasSource());
        });
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        return box;
    }

    private Control NumericSlider(string title, float min, float max, Func<float> get, Action<float> set,
        string suffix, Func<bool>? enabled = null)
    {
        var slider = new Slider { Minimum = min, Maximum = max, SmallChange = 1, LargeChange = 5 };
        var box = Number(get, v => set(Math.Clamp(v, min, max)), enabled, suffix);
        var row = new Grid { ColumnDefinitions = new("*,66"), ColumnSpacing = 5 };
        row.Children.Add(slider);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        _refresh.Add(() =>
        {
            slider.Value = get();
            slider.IsEnabled = !_busy && (enabled?.Invoke() ?? HasSource());
        });
        slider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) _canvas.BeginSliderEdit();
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        slider.PointerCaptureLost += (_, _) => _canvas.EndSliderEdit();
        slider.LostFocus += (_, _) => _canvas.EndSliderEdit();
        slider.ValueChanged += (_, _) => { if (!_sync) set((float)slider.Value); };
        return Field(title, row);
    }

    private string[] Ops() => [T("合并", "Add"), T("减去", "Subtract"), T("交叉", "Intersect"), T("排除", "Exclude")];
    private bool HasSource() => _canvas.Source is not null;
    private bool HasOutput => _canvas.HasMask || _canvas.Crop is not null;
    private bool Exportable() => HasSource() && (HasOutput || _canvas.HasDraft);

    private void RefreshCamera()
    {
        if (_zoom is not null) _zoom.Text = $"{_canvas.CamScale:P0}" + (_canvas.HighResolution ? " HD" : "");
        if (_mapHost == null) return;
        _mapHost.IsVisible = _showMap && _canvas.NeedsMap && !IsBusy;
        _mapHost.Child?.InvalidateVisual();
    }

    private void Refresh()
    {
        if (_disposed) return;
        _sync = true;
        try
        {
            foreach (var update in _refresh) update();
            _shapeRows.IsEnabled = !IsBusy;
            RefreshCamera();
            RefreshShapeRows();
        }
        finally { _sync = false; }
    }


    internal static readonly string[] ImagePatterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.psd"];
    internal static bool IsSupported(string name) => ImagePatterns.Contains("*" + Path.GetExtension(name).ToLowerInvariant());

    internal async Task LoadPathAsync(string path)
    {
        if (IsBusy || _disposed) return;
        try
        {
            if (await _storage.TryGetFileFromPathAsync(path) is { } file) await LoadAsync(file);
            else Notify("无法打开图片，保留当前草稿。", "Cannot open image. Draft preserved.");
        }
        catch (Exception ex) { if (!_disposed) Report(ex); }
    }

    internal async Task PickAsync()
    {
        if (IsBusy || _disposed) return;
        try
        {
            var files = await _storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("上传图片 / PSD", "Upload Image / PSD"),
                FileTypeFilter = [new FilePickerFileType("Image / PSD") { Patterns = ImagePatterns }]
            });
            if (files.FirstOrDefault() is { } file) await LoadAsync(file);
        }
        catch (Exception ex) { Report(ex); }
    }

    private void WireCanvas()
    {
        _canvas.MenuRequested += ShowCanvasMenu;
        _canvas.DetailFailed += Report;
        _canvas.Changed += Refresh;
        var source = _canvas;
        CutoutEditState previous = source.EditSnapshot();
        var options = source.GuideOptions;
        source.Changed += () =>
        {
            var next = source.EditSnapshot();
            bool changed = options != source.GuideOptions || !previous.Shapes.SequenceEqual(next.Shapes) ||
                previous with { Shapes = next.Shapes, Active = next.Active, Selected = next.Selected } != next;
            options = source.GuideOptions;
            previous = next;
            if (changed && !_loadingSource && !_disposed && _sourceInitialized && _canvas == source) Edited?.Invoke();
        };
        _canvas.CameraChanged += RefreshCamera;
        _canvas.HoleDetected += () => Notify("检测到主体内的空洞，路径已设为「排除」", "Inner path set to Exclude");
    }

    private async Task<bool> ConfirmAsync(string title, string message, string action) =>
        TopLevel.GetTopLevel(this) is MainWindow owner &&
        await owner.ShowChoiceDialogAsync(title, message, action, null, T("取消", "Cancel"), defaultCancel: true) == 0 && !_disposed;

    // Every trial starts at the same placement. Project files restore edits but not undo stacks.
    private static readonly CutoutTransform TrialStart = new(1, 0, 0);
    private bool HasTrialEdits => _canvas.CanUndo || _canvas.CanRedo || _canvas.HasDraft || HasOutput ||
        _canvas.Transform != TrialStart || _canvas.Rotation != 0 || _canvas.FlipH || _canvas.FlipV ||
        _canvas.Feather != 0 || _canvas.Shapes.Count != 0 ||
        _original is { } original && (_canvas.GuideOptions != original.Canvas.GuideOptions ||
            !_canvas.EnvironmentState().Guides.SequenceEqual(original.Canvas.EnvironmentState().Guides));

    private Task<bool> ConfirmDiscardTrialAsync() => ConfirmAsync(
        T("放弃当前试用图的编辑？", "Discard Trial Edits?"),
        T($"「{_fileName}」的路径和构图将丢失。最初的草稿仍会保留。",
            $"Edits to {_fileName} will be discarded. The original draft will be preserved."),
        T("放弃试用图编辑", "Discard Trial Edits"));

    private void SwitchCanvas(CutoutCanvasControl next)
    {
        _canvas.Deactivate();
        _canvas.ReleaseDetail();
        next.ReferenceUnderlay = _canvas.ReferenceUnderlay;
        next.ReferenceOverlay = _canvas.ReferenceOverlay;
        _canvas.ReferenceUnderlay = _canvas.ReferenceOverlay = null;
        next.Snapping = _canvas.Snapping;
        _canvas = next;
    }

    public async Task RestoreOriginalAsync()
    {
        if (IsBusy || _disposed || _original is not { } original) return;
        if (HasTrialEdits && !await ConfirmDiscardTrialAsync()) return;
        var trial = _canvas;
        SwitchCanvas(original.Canvas);
        trial.Dispose();
        // Re-arm detail after restoring the original bytes below.
        _original = null;
        _fileName = original.Name;
        _fullSourcePath = original.Path;
        _fullSourceBytes = original.Bytes;
        _fullSourceApplyLevels = original.ApplyLevels;
        _sourceReplaced = original.WasReplaced;
        AspectX = original.AspectX;
        AspectY = original.AspectY;
        ConfigureDetail();
        _canvas.IsEnabled = true;
        BuildLayout();
        _canvas.Focus();
        Edited?.Invoke();
        Notify("已恢复原草稿", "Original draft restored");
    }

    internal async Task LoadAsync(IStorageFile file)
    {
        if (IsBusy || _disposed || !IsSupported(file.Name)) return;
        int rev = ++_sourceLoadRev;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;

        _loadingSource = true;
        SetBusy(true);
        List<SKBitmap>? mips = null;
        try
        {
            bool isPsd = file.Name.EndsWith(".psd", StringComparison.OrdinalIgnoreCase);
            await using var input = await file.OpenReadAsync();
            var loaded = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                // Keep the exact source used to build the proxy, even if the file is moved later.
                ImmutableMediaBytes bytes;
                if (isPsd)
                {
                    using var seekable = input.CanSeek ? null : ImmutableMediaBytes.FromStream(input).OpenReadStream();
                    var rgba = PsdReader.ReadFlattened(seekable ?? input);
                    bytes = ImmutableMediaBytes.FromCopy(EncodePng(rgba));
                }
                else bytes = ImmutableMediaBytes.FromStream(input);
                ct.ThrowIfCancellationRequested();
                using var ms = bytes.OpenReadStream();
                var decoded = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(ms, InteractiveProxyMaxEdge, "Invalid image.");
                var proxy = decoded.Bitmap;
                try
                {
                    var built = CutoutCanvasControl.BuildMipPyramid(proxy, ct);
                    return (Mips: built, NatW: decoded.NaturalWidth, NatH: decoded.NaturalHeight, Bytes: bytes);
                }
                catch
                {
                    proxy.Dispose();
                    throw;
                }
            }, ct);

            mips = loaded.Mips;
            if (_disposed || rev != _sourceLoadRev || ct.IsCancellationRequested)
            {
                DisposeBitmaps(mips);
                return;
            }
            if (_original is not null && HasTrialEdits && !await ConfirmDiscardTrialAsync())
            {
                DisposeBitmaps(mips);
                return;
            }
            // Keep A's live editor (including camera, handles and both history stacks).
            // B and later trials share one separate editor. Failed decodes never reach this point.
            var environment = _canvas.EnvironmentState();
            bool saveOriginal = _original is null && HasSource();
            if (saveOriginal)
            {
                _original = new(_canvas, _fileName, _fullSourcePath, _fullSourceBytes, _fullSourceApplyLevels,
                    _sourceReplaced, AspectX, AspectY);
                SwitchCanvas(new(_docW, _docH, ComputePlacement) { ClipToBounds = true, Focusable = true, IsEnabled = false });
                WireCanvas();
            }
            if (TopLevel.GetTopLevel(this) is MainWindow owner) owner.ProtectPath(file.TryGetLocalPath());
            _fileName = file.Name;
            _fullSourcePath = null;
            _fullSourceBytes = loaded.Bytes;
            _fullSourceApplyLevels = false;
            ReplaceSourceWithMips(mips, loaded.NatW, loaded.NatH);
            _canvas.UseEnvironment(environment);
            Edited?.Invoke();
            mips = null;
            if (saveOriginal) BuildLayout();
            Notify($"已加载 {file.Name}（{loaded.NatW} × {loaded.NatH} px）",
                $"Loaded {file.Name} ({loaded.NatW} × {loaded.NatH} px)");
        }
        catch (OperationCanceledException)
        {
            DisposeBitmaps(mips);
        }
        catch (Exception ex)
        {
            DisposeBitmaps(mips);
            if (!_disposed && rev == _sourceLoadRev) Report(ex);
        }
        finally
        {
            _loadingSource = false;
            SetBusy(false);
        }
    }

    private void ReplaceSourceWithMips(IReadOnlyList<SKBitmap> mips, int naturalWidth, int naturalHeight,
        PortraitMask? mask = null, int baseMode = 0)
    {
        _sourceReplaced = true;
        _sourceInitialized = true;
        _initialLoadFailed = false;
        AspectX = AspectY = 1;
        _canvas.Rotation = 0;
        _canvas.FlipH = _canvas.FlipV = false;
        _canvas.DefaultFrame = null;
        _canvas.SetSourceWithMips(mips, naturalWidth, naturalHeight, TrialStart, mask, baseMode);
        ConfigureDetail();
    }

    private async Task TrimAsync()
    {
        if (IsBusy || _canvas.Source is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var modes = new ComboBox
        {
            ItemsSource = new[] { T("透明像素", "Transparent Pixels"), T("左上角像素颜色", "Top Left Pixel Color"),
                T("右下角像素颜色", "Bottom Right Pixel Color"), T("手动调整边距（原图像素）", "Manual margins (source pixels)") },
            SelectedIndex = _canvas.Crop is null ? 0 : 3, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var edges = new[] { T("顶", "Top"), T("左", "Left"), T("底", "Bottom"), T("右", "Right") }
            .Select(s => new CheckBox { Content = s, IsChecked = true }).ToArray();
        var edgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var edge in edges) edgeRow.Children.Add(edge);
        int width = _canvas.NaturalWidth, height = _canvas.NaturalHeight;
        var crop = _canvas.Crop;
        int[] margins = [(int)Math.Round((crop?.Top ?? 0) * height), (int)Math.Round((crop?.Left ?? 0) * width),
            height - (int)Math.Round((crop?.Bottom ?? 1) * height), width - (int)Math.Round((crop?.Right ?? 1) * width)];
        var inputs = margins.Select(v => new TextBox { Text = v.ToString(CultureInfo.InvariantCulture), MaxLength = 8 }).ToArray();
        var manual = new StackPanel { Spacing = 6, Children =
        {
            Pair(Field(T("顶部", "Top"), inputs[0]), Field(T("左侧", "Left"), inputs[1])),
            Pair(Field(T("底部", "Bottom"), inputs[2]), Field(T("右侧", "Right"), inputs[3]))
        } };
        var automatic = Field(T("裁切边缘", "Trim Away"), edgeRow);
        var dialog = new Window
        {
            Title = T("非破坏性裁切", "Non-destructive Crop"), Width = 360, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, Background = _theme.Bg,
            RequestedThemeVariant = owner.ActualThemeVariant
        };
        var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true };
        var confirm = new Button { Content = T("确定", "OK"), IsDefault = true };
        _theme.StyleStudioCancel(cancel);
        _theme.StyleStudioConfirm(confirm);
        cancel.Click += (_, _) => dialog.Close(false);
        var error = Label(T("请输入非负整数，至少保留 1 × 1 像素。", "Use whole, non-negative margins and keep at least one pixel."));
        error.Foreground = _theme.DangerText;
        void Validate()
        {
            manual.IsVisible = modes.SelectedIndex == 3;
            automatic.IsVisible = !manual.IsVisible;
            bool valid = true;
            for (int i = 0; i < inputs.Length; i++)
                valid &= int.TryParse(inputs[i].Text, NumberStyles.None, CultureInfo.InvariantCulture, out margins[i]);
            valid &= (long)margins[0] + margins[2] < height && (long)margins[1] + margins[3] < width;
            error.IsVisible = manual.IsVisible && !valid;
            confirm.IsEnabled = manual.IsVisible ? valid : edges.Any(e => e.IsChecked == true);
        }
        foreach (var box in inputs) box.TextChanged += (_, _) => Validate();
        foreach (var edge in edges) edge.IsCheckedChanged += (_, _) => Validate();
        modes.SelectionChanged += (_, _) => Validate();
        Validate();
        confirm.Click += (_, _) => { Validate(); if (confirm.IsEnabled) dialog.Close(true); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children = { Label(T($"原图 {width} × {height} px，保留构图和蒙版。", $"Source {width} × {height} px. Placement and mask stay fixed.")),
                Field(T("基于", "Based On"), modes), automatic, manual, error, Pair(cancel, confirm) }
        };
        _theme.FrameDialog(dialog, "CROP");
        if (!await dialog.ShowDialog<bool>(owner) || _disposed) return;
        int mode = modes.SelectedIndex;
        var selected = edges.Select(edge => edge.IsChecked == true).ToArray();
        SetBusy(true);
        try
        {
            var bounds = mode == 3 ? new SKRectI(margins[1], margins[0], width - margins[3], height - margins[2])
                : await Task.Run(() =>
                {
                    using var full = AcquireFullResolutionSource();
                    if (full.Bitmap.Width != width || full.Bitmap.Height != height)
                        throw new InvalidOperationException(T("原图尺寸已改变，请重新载入。", "Source dimensions changed. Reload the portrait."));
                    return CutoutRaster.TrimBounds(full.Bitmap, mode, selected[0], selected[1], selected[2], selected[3]);
                });
            if (_disposed) return;
            if (bounds.IsEmpty)
            {
                Notify("未检测到可保留的像素", "No pixels would remain after trimming");
                return;
            }
            var next = PortraitCrop.FromPixels(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, width, height);
            if (next == crop || next is null && mode != 3)
            {
                Notify("没有需要裁切的边缘", "No matching edges to trim");
                return;
            }
            _canvas.SetCropRatio(0);
            _canvas.SetCrop(next);
            Notify($"已调整可见范围：{bounds.Width} × {bounds.Height} px（可撤销）", $"Visible area: {bounds.Width} × {bounds.Height} px (undoable)");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetBusy(false); }
    }

    private async Task<bool> ResolveDraftAsync()
    {
        int count = _canvas.DraftCount;
        if (count == 0) return true;
        if (!_canvas.CanClose)
        {
            if (await ConfirmAsync(T("路径尚未闭合", "Open Path"),
                T($"当前只有 {count} 个锚点，至少需要 3 个才能闭合。取消可继续绘制。放弃后将返回工作台，可用 Ctrl+Z 恢复。",
                    $"Only {count} of 3 required anchors. Cancel to keep drawing. Discard returns to the editor and can be undone with Ctrl+Z."),
                T("放弃此路径", "Discard Path"))) _canvas.DiscardDraft();
            if (!_disposed) _canvas.Focus();
            return false;
        }
        if (!await ConfirmAsync(T("路径尚未闭合", "Open Path"),
            T($"是否闭合这条含 {count} 个锚点的路径并继续？取消将保留未闭合的路径。",
                $"Close the {count}-anchor path and continue? Cancel to keep the path open."),
            T("闭合并继续", "Close Path & Continue"))) return false;
        _canvas.ClosePath();
        return true;
    }

    public Task<bool> ApplyForLeaveAsync() => ApplyCoreAsync(false, true);

    private Task<bool> ApplyAsync(bool includeBackground) => ApplyCoreAsync(includeBackground, false);

    private async Task<bool> ApplyCoreAsync(bool includeBackground, bool alreadyConfirmed)
    {
        if (IsBusy || _disposed || _applyCommitted || !HasSource()) return false;
        if (includeBackground && (!_hasBackground || !Exportable())) return false;
        if (_original != null && !alreadyConfirmed && !await ConfirmAsync(
                T("应用新立绘并释放原草稿？", "Apply replacement and release original draft?"),
                T($"将替换「{_original.Name}」。主画布可撤销换图，但未应用的路径和工作台历史将释放。",
                    $"This replaces {_original.Name}. Canvas undo restores the image, but not the uncommitted draft or Studio history."),
                T("应用新图", "Apply Replacement"))) return false;
        if (!_sourceReplaced && _fullSourcePath is { } path)
        {
            SetBusy(true);
            try { using var check = await Task.Run(() => PortraitSourceValidator.OpenVerified(path, _sourceToken)); }
            catch (Exception ex) { Report(ex); return false; }
            finally { SetBusy(false); }
            if (_disposed) return false;
        }
        if (!await ResolveDraftAsync()) return false;
        if (includeBackground && !await ConfirmAsync(T("替换立绘和背景？", "Replace Portrait & Background?"),
            T("将把当前抠图合成为像素并覆盖两层，蒙版将无法再编辑。", "This flattens the mask and overwrites both layers. The mask will no longer be editable."),
            T("替换两层", "Replace Both"))) return false;
        _canvas.FinishTransform(true);
        if (!includeBackground)
        {
            var transform = _canvas.Transform;
            var replacement = _sourceReplaced ? new CutoutReplacement(_fullSourceBytes, _canvas.NaturalWidth, _canvas.NaturalHeight) : null;
            var mask = !_sourceReplaced && !MaskModified ? _initialMask : _canvas.HasMask ? _canvas.Mask : null;
            bool accepted = MaskApplied?.Invoke(mask,
                !_sourceReplaced && transform.Scale == InitialTransform.Scale ? null : transform.Scale,
                !_sourceReplaced && transform.X == InitialTransform.X ? null : transform.X,
                !_sourceReplaced && transform.Y == InitialTransform.Y ? null : transform.Y, replacement, _canvas.Crop) ?? false;
            if (accepted) _applyCommitted = true;
            return accepted;
        }

        SetBusy(true);
        try
        {
            var baked = await BakeAsync(true);
            var bytes = await Task.Run(() => (EncodePng(baked.Character),
                baked.Background is { } bg ? EncodePng(bg) : null));
            if (_disposed) return false;
            bool accepted = CutoutBakedApplied?.Invoke(bytes.Item1, bytes.Item2, _fileName, includeBackground) ?? false;
            if (accepted) _applyCommitted = true;
            return accepted;
        }
        catch (Exception ex) { Report(ex); return false; }
        finally { SetBusy(false); }
    }

    private async Task ExportAsync(bool psd)
    {
        if (IsBusy || _disposed || !Exportable() || !await ResolveDraftAsync() || !HasOutput) return;
        _canvas.FinishTransform(true);
        SetBusy(true);
        try
        {
            var extension = psd ? "psd" : "png";
            string name = Path.GetFileNameWithoutExtension(_fileName);
            var file = await _storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = psd ? T("导出双层 PSD", "Export Two-Layer PSD") : T("导出人物 PNG", "Export Character PNG"),
                ShowOverwritePrompt = true, DefaultExtension = extension, SuggestedFileName = $"{name}-cutout.{extension}",
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }]
            });
            if (file is null || _disposed) return;
            if (TopLevel.GetTopLevel(this) is MainWindow owner) owner.GuardOutput(file.TryGetLocalPath());
            var baked = await BakeAsync(psd);
            if (_disposed) return;
            string copy = name + T(" 拷贝", " Copy");
            string? localPath = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await Task.Run(() =>
                {
                    using var ms = new MemoryStream();
                    if (!psd) PngExport.Write(ms, baked.Character);
                    else WritePsd(ms);
                    PairedExportWriter.WriteSingleAtomic(localPath, ms.ToArray(), isPsd: psd);
                });
            }
            else
            {
                await using var output = await file.OpenWriteAsync();
                await Task.Run(() =>
                {
                    if (output.CanSeek) output.SetLength(0);
                    if (!psd) PngExport.Write(output, baked.Character);
                    else if (output.CanSeek) WritePsd(output);
                    else
                    {
                        using var seekable = new MemoryStream();
                        WritePsd(seekable);
                        seekable.Position = 0;
                        seekable.CopyTo(output);
                    }
                });
            }
            if (!_disposed) Notify($"已导出 {file.Name}", $"Exported {file.Name}");

            void WritePsd(Stream stream)
            {
                var background = baked.Background!;
                PsdWriter.Write(stream, background,
                    [new(LayerRole.Back, copy, background), new(LayerRole.Character, name, baked.Character)]);
            }
        }
        catch (Exception ex) { Report(ex); }
        finally { SetBusy(false); }
    }

    private readonly struct FullSourceLease(SKBitmap bitmap, bool owned) : IDisposable
    {
        public SKBitmap Bitmap { get; } = bitmap;
        public void Dispose() { if (owned) Bitmap.Dispose(); }
    }

    private FullSourceLease AcquireFullResolutionSource()
    {
        var current = _canvas.Source!;
        using var linked = _fullSourcePath != null ? PortraitSourceValidator.OpenVerified(_fullSourcePath, _sourceToken) : null;
        if (_canvas.NaturalWidth <= current.Width && _canvas.NaturalHeight <= current.Height)
            return new FullSourceLease(current, owned: false);

        SKBitmap full;
        if (!_fullSourceBytes.IsEmpty)
        {
            using var ms = _fullSourceBytes.OpenReadStream();
            full = BitmapDecodeCache.DecodeStreamBounded(ms, 0);
        }
        else if (linked != null)
        {
            full = BitmapDecodeCache.DecodeStreamBounded(linked, 0);
        }
        else
        {
            return new FullSourceLease(current, owned: false);
        }

        if (_fullSourceApplyLevels)
            BitmapDecodeCache.ApplyAlphaLevelsLut(full, _fullSourceAlphaBlack, _fullSourceAlphaWhite, _fullSourceAlphaGamma);
        return new FullSourceLease(full, owned: true);
    }

    private Task<(RgbaBuffer Character, RgbaBuffer? Background)> BakeAsync(bool includeBackground)
    {
        var rect = _canvas.SourceRect;
        var mask = _canvas.HasMask ? _canvas.Mask : null;
        var crop = _canvas.Crop;
        var frame = _canvas.DefaultFrame;
        float rotation = _canvas.Rotation;
        bool flipH = _canvas.FlipH, flipV = _canvas.FlipV;
        return Task.Run(() =>
        {
            using var fullLease = AcquireFullResolutionSource();
            return CutoutRaster.Bake(fullLease.Bitmap, _docW, _docH, rect, mask, frame, rotation, flipH, flipV, includeBackground, crop);
        });
    }

    private static byte[] EncodePng(RgbaBuffer image)
    {
        using var output = new MemoryStream();
        PngExport.Write(output, image);
        return output.ToArray();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _canvas.IsEnabled = !busy && !_loadingSource;
        if (_disposed && !busy && !_loadingSource) _canvas.Dispose();
        else Refresh();
    }

    private void Report(Exception ex)
    {
        if (!_disposed) Notify($"抠图工作台操作失败：{ex.Message}", $"Cutout Studio operation failed: {ex.Message}");
    }

}
