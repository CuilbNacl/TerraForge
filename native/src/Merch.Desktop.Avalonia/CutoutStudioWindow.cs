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

internal sealed class CutoutStudioView : UserControl
{
    private readonly int _docW;
    private readonly int _docH;
    private readonly PreviewPortraitPlacement _placement;
    private readonly bool _hasBackground;
    private readonly Func<bool, string> _templateLabel;
    private readonly IStorageProvider _storage;
    private readonly Action<Func<bool, string>> _status;
    private readonly CutoutCanvasControl _canvas;
    private readonly Grid _stage = new();
    private readonly List<Action> _refresh = [];
    private StackPanel _shapeRows = new() { Spacing = 4 };
    private PortraitMaskShape[] _shownShapes = [];
    private int _shownActive = -2;
    private UiTheme _theme;
    private bool _english;
    private bool _sync;
    private bool _busy;
    private bool _disposed;
    private bool _sourceReplaced;
    private string _fileName;

    public event Action<PortraitMask?, float?, float?, float?>? MaskApplied;
    public event Action<byte[], byte[]?, string, bool>? CutoutBakedApplied;

    public CutoutStudioView(string templateId, int docW, int docH, DocumentSnapshot document, bool english,
        PreviewSandwich? reference, UiTheme theme, bool hasBackground, Func<bool, string> templateLabel,
        IStorageProvider storage, Action<Func<bool, string>> status)
    {
        _docW = docW;
        _docH = docH;
        _theme = theme;
        _english = english;
        _hasBackground = hasBackground;
        _templateLabel = templateLabel;
        _storage = storage;
        _status = status;
        _placement = reference?.Placement ?? new PreviewPortraitPlacement(templateId, docW, docH);
        if (document.PortraitCanvasAligned) _placement = _placement.CanvasAligned();
        _fileName = Path.GetFileName(document.PortraitFilePath) ?? "portrait.png";
        _canvas = new(docW, docH, ComputePlacement)
        {
            ClipToBounds = true, Focusable = true,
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

        try
        {
            if (document.HasPortrait)
            {
                using Stream input = !string.IsNullOrWhiteSpace(document.PortraitFilePath) && File.Exists(document.PortraitFilePath)
                    ? File.OpenRead(document.PortraitFilePath) : new MemoryStream(document.PortraitBytes.ToArray(), false);
                var source = BitmapDecodeCache.DecodeStreamBounded(input, 0);
                if (document.PortraitAlphaLevelsEnabled)
                    BitmapDecodeCache.ApplyAlphaLevelsLut(source, document.PortraitAlphaBlack,
                        document.PortraitAlphaWhite, document.PortraitAlphaGamma);
                if (templateId == "nameplate" && !document.PortraitCanvasAligned)
                    _canvas.DefaultFrame = new(docW * PortraitPlacement.NameplateFrameLeft, 0,
                        docW * PortraitPlacement.NameplateFrameRight, docH);
                var mask = document.PortraitMask;
                int baseMode = mask?.StartOpaque == true ? 1
                    : _canvas.DefaultFrame.HasValue && (mask is null || mask.UseDefaultFrame) ? 2 : 0;
                _canvas.SetSource(source, InitialTransform, mask, baseMode);
            }
            _canvas.Changed += Refresh;
            _canvas.CameraChanged += RefreshCamera;
            _canvas.HoleDetected += () => Notify("检测到主体内的空洞，路径已设为「排除」", "Inner path set to Exclude");
            DragDrop.SetAllowDrop(_stage, true);
            _stage.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = !_busy && e.DataTransfer.TryGetFiles()?.Any(f => IsSupported(f.Name)) == true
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
        }
        catch
        {
            _canvas.Dispose();
            throw;
        }
    }

    private CutoutTransform InitialTransform { get; }
    private float AspectX { get; set; }
    private float AspectY { get; set; }
    private TextBlock? _zoom;

    public void ApplyTheme(UiTheme theme) { _theme = theme; BuildLayout(); }
    public void ApplyLanguage(bool english) { _english = english; BuildLayout(); }
    public bool HandleKeyDown(KeyEventArgs e) => !_busy && _canvas.HandleKeyDown(e);
    public bool HandleKeyUp(KeyEventArgs e) => _canvas.HandleKeyUp(e);
    public void Deactivate() => _canvas.Deactivate();

    public void DisposePortrait()
    {
        _disposed = true;
        _canvas.Deactivate();
        if (!_busy) _canvas.Dispose();
    }

    private string T(string zh, string en) => I18n.T(_english, zh, en);
    private void Notify(string zh, string en) => _status(english => I18n.T(english, zh, en));
    private static SKImage AsImage(RgbaBuffer pixels) => SKImage.FromPixelCopy(
        new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), pixels.Pixels);

    private SKRect ComputePlacement(CutoutTransform transform)
    {
        if (_canvas.Source is not { } source) return SKRect.Empty;
        if (_sourceReplaced)
        {
            float scale = _docH / (float)source.Height * transform.Scale;
            float w = source.Width * scale, h = source.Height * scale;
            return SKRect.Create((_docW - w) / 2 + transform.X, (_docH - h) / 2 + transform.Y, w, h);
        }
        var (x, y, width, height) = _placement.ComputeRect(source.Width, source.Height,
            transform.Scale, transform.X, transform.Y, AspectX, AspectY);
        return SKRect.Create(x, y, width, height);
    }

    private void BuildLayout()
    {
        _refresh.Clear();
        _shownActive = -2;
        _canvas.ApplyTheme(_theme);
        Background = _theme.Bg;
        if (_stage.Parent is Border oldStage) oldStage.Child = null;
        _shapeRows = new StackPanel { Spacing = 4 };
        var root = new Grid { RowDefinitions = new("Auto,*"), Margin = new Thickness(8), RowSpacing = 8 };
        root.Children.Add(Panel(BuildToolbar()));
        var body = new Grid { ColumnDefinitions = new("*,296"), ColumnSpacing = 8 };
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        BuildStage();
        body.Children.Add(new Border
        {
            Child = _stage, Background = _theme.StageBg, BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true
        });
        var sidebar = Panel(new ScrollViewer { Content = BuildInspector(), HorizontalScrollBarVisibility =
            global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Grid.SetColumn(sidebar, 1);
        body.Children.Add(sidebar);
        Content = root;
        Refresh();
    }

    private Border Panel(Control child) => new()
    {
        Child = child, Background = _theme.Panel, BorderBrush = _theme.Border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(8)
    };

    private Control BuildToolbar()
    {
        var left = new WrapPanel();
        var right = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        left.Children.Add(Button(() => _canvas.Source is null ? T("上传图片 / PSD", "Upload Image / PSD")
            : T("更换图片 / PSD", "Replace Image / PSD"), async () => await PickAsync(), primary: true));
        var tools = new[] { T("移动 (V)", "Move (V)"), T("钢笔 (P)", "Pen (P)"), T("锚点 (A)", "Anchor (A)"), T("抓手 (H)", "Hand (H)") };
        left.Children.Add(Segment(tools.Select((label, i) => Button(() => label,
            () => _canvas.SetTool((CutoutTool)i), selected: () => (int)_canvas.Tool == i)).ToArray()));
        var transform = Button(() => _canvas.IsTransforming ? T("自由变换中", "Transforming") : T("自由变换 (T)", "Free Transform (T)"),
            _canvas.ToggleTransform, HasSource, selected: () => _canvas.IsTransforming);
        left.Children.Add(Segment(transform,
            Button(() => "✕", () => _canvas.FinishTransform(false), visible: () => _canvas.IsTransforming),
            Button(() => T("✓ 确定", "✓ Confirm"), () => _canvas.FinishTransform(true), visible: () => _canvas.IsTransforming)));
        left.Children.Add(Button(() => T("裁切", "Trim"), async () => await TrimAsync(), HasSource));
        left.Children.Add(Segment(Ops().Select((label, i) => Button(() => label,
            () => _canvas.SetOperation((PortraitMaskOperation)i),
            selected: () => (int)_canvas.Operation == i, dot: CutoutCanvasControl.OpBrushes[i])).ToArray()));

        _zoom = Label("", muted: true);
        _zoom.Margin = new Thickness(6, 0);
        _zoom.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(_zoom);
        right.Children.Add(Button(() => T("模板参考", "Template Reference"),
            () => _canvas.SetReference(!_canvas.ReferenceEnabled, _canvas.ReferenceOpacity),
            () => _canvas.ReferenceOverlay is not null, selected: () => _canvas.ReferenceEnabled));
        right.Children.Add(Button(() => T("标尺/基准线", "Rulers / Guides"), _canvas.ToggleRulers,
            selected: () => _canvas.ShowRulers));
        right.Children.Add(Button(() => T("清除基准线", "Clear Guides"), _canvas.ClearGuides, visible: () => _canvas.HasGuides));
        right.Children.Add(Button(() => T("适应", "Fit"), _canvas.FitViewport, HasSource));
        right.Children.Add(Segment(Button(() => T("撤销", "Undo"), _canvas.Undo, () => _canvas.CanUndo),
            Button(() => T("重做", "Redo"), _canvas.Redo, () => _canvas.CanRedo)));
        var previews = new[] { T("红膜", "Red Overlay"), T("人物层", "Character"), T("背景层", "Background") };
        right.Children.Add(Segment(previews.Select((label, i) => Button(() => label,
            () => _canvas.SetPreview((CutoutPreview)i), selected: () => (int)_canvas.Preview == i)).ToArray()));
        var toolbar = new Grid { ColumnDefinitions = new("1.35*,*"), ColumnSpacing = 8 };
        Grid.SetColumn(right, 1);
        toolbar.Children.Add(left);
        toolbar.Children.Add(right);
        return toolbar;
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
            Margin = new Thickness(24), Background = _theme.DropzoneBg, CornerRadius = new CornerRadius(12),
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
        hintPill.IsHitTestVisible = false;
        hintPill.HorizontalAlignment = HorizontalAlignment.Center;
        hintPill.VerticalAlignment = VerticalAlignment.Bottom;
        hintPill.Margin = new Thickness(12, 0, 12, 12);
        _stage.Children.Add(empty);
        _stage.Children.Add(hintPill);
        _refresh.Add(() =>
        {
            empty.IsVisible = !HasSource();
            hintPill.IsVisible = HasSource();
            hint.Text = _canvas.IsTransforming
                ? T("拖动移动或缩放 · Alt 居中 · Enter 确定 · Esc 取消", "Drag to move or scale · Alt centers · Enter confirms · Esc cancels")
                : _canvas.Tool switch
                {
                    CutoutTool.Pen => T("拖拉贝塞尔手柄 · Shift 吸附 · Alt 编辑 · 点击起点闭合",
                        "Drag Bézier handles · Shift snaps · Alt edits · Click first anchor to close"),
                    CutoutTool.Select => T("拖动锚点或手柄 · 双击切换平滑 · Delete 删除", "Drag points or handles · Double-click to smooth · Delete removes"),
                    _ => T("拖动平移 · Alt + 滚轮缩放", "Drag to pan · Alt + wheel zooms")
                };
        });
    }

    private Control BuildInspector()
    {
        var source = Label("", muted: true);
        _refresh.Add(() => source.Text = (_canvas.Source is { } bitmap
            ? T($"原图 {bitmap.Width} × {bitmap.Height} px", $"Source {bitmap.Width} × {bitmap.Height} px") + "\n"
            : "") + T($"目标 {_docW} × {_docH} px · 600 DPI", $"Target {_docW} × {_docH} px · 600 DPI"));
        var x = Number(() => _canvas.Transform.X, value => _canvas.SetTransform(_canvas.Transform with { X = value }));
        var y = Number(() => _canvas.Transform.Y, value => _canvas.SetTransform(_canvas.Transform with { Y = value }));
        var composition = Section(T($"画布构图与重采样（{_templateLabel(false)}）", $"Composition & Resampling ({_templateLabel(true)})"),
            source,
            NumericSlider(T("原图缩放", "Source Scale"), 20, 400, () => _canvas.Transform.Scale * 100,
                v => _canvas.SetTransform(_canvas.Transform with { Scale = v / 100 }), "%"),
            Pair(Field(T("X 偏移", "X Offset"), x), Field(T("Y 偏移", "Y Offset"), y)),
            Button(() => T("重置构图裁切", "Reset Composition"), () => _canvas.SetTransform(
                _sourceReplaced ? new(1, 0, 0) : InitialTransform), HasSource));

        var reference = Section(T("模板图层参考预览", "Template Layer Reference"),
            Check(T("模板图层参考预览", "Show Template Layers"), () => _canvas.ReferenceEnabled,
                v => _canvas.SetReference(v, _canvas.ReferenceOpacity), () => _canvas.ReferenceOverlay is not null),
            NumericSlider(T("参考层不透明度", "Reference Opacity"), 15, 100, () => _canvas.ReferenceOpacity * 100,
                v => _canvas.SetReference(_canvas.ReferenceEnabled, v / 100), "%", () => _canvas.ReferenceOverlay is not null));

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
        var mask = Section(T("蒙版设置", "Mask Settings"), Field(T("基础蒙版", "Mask Base"), baseMode),
            NumericSlider(T("边缘羽化", "Edge Feather"), 0, 24, () => _canvas.Feather,
                v => _canvas.SetMaskOptions(_canvas.BaseMode, _canvas.Invert, v), " px"),
            Check(T("反相选区", "Invert Selection"), () => _canvas.Invert,
                value => _canvas.SetMaskOptions(_canvas.BaseMode, value, _canvas.Feather), HasSource));

        var pathsTitle = Label("", bold: true);
        pathsTitle.VerticalAlignment = VerticalAlignment.Center;
        _refresh.Add(() => pathsTitle.Text = T($"布尔路径（{_canvas.Shapes.Count}）", $"Boolean Paths ({_canvas.Shapes.Count})"));
        var clear = Button(() => T("清空", "Clear"), _canvas.ClearShapes, () => _canvas.Shapes.Count > 0 || _canvas.HasDraft);
        var pathsHeader = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        pathsHeader.Children.Add(clear);
        pathsHeader.Children.Add(pathsTitle);
        var paths = Panel(new StackPanel { Spacing = 6, Children =
        {
            pathsHeader,
            new ScrollViewer { MaxHeight = 210, Content = _shapeRows }
        } });

        var primary = Button(() => _hasBackground
            ? T($"一键应用到「{_templateLabel(false)}」（立绘+背景）", $"Apply to {_templateLabel(true)} (Both Layers)")
            : _sourceReplaced ? T($"应用人物抠图到「{_templateLabel(false)}」", $"Apply Cutout to {_templateLabel(true)}")
                : T($"应用钢笔蒙版到「{_templateLabel(false)}」", $"Apply Pen Mask to {_templateLabel(true)}"),
            async () => await ApplyAsync(_hasBackground),
            () => HasSource() && (!_hasBackground && !_sourceReplaced || _canvas.HasMask || _canvas.CanClose), true);
        var secondary = Button(() => _sourceReplaced ? T("仅应用人物抠图（不含背景）", "Apply Character Only")
                : T("应用矢量蒙版（仅裁切立绘）", "Apply Vector Mask"),
            async () => await ApplyAsync(false),
            () => HasSource() && (!_sourceReplaced || _canvas.HasMask || _canvas.CanClose), visible: () => _hasBackground);
        var export = Section(T("应用与导出（人物立绘 + 完整背景）", "Apply & Export (Character + Background)"),
            primary, secondary,
            Pair(Button(() => T("导出双层 PSD", "Export Two-Layer PSD"), async () => await ExportAsync(true), Exportable),
                Button(() => T("导出人物 PNG", "Export Character PNG"), async () => await ExportAsync(false), Exportable)));
        return new StackPanel { Spacing = 8, Children = { composition, reference, mask, paths, export } };
    }

    private Control Section(string title, params Control[] fields)
    {
        var stack = new StackPanel { Spacing = 7 };
        stack.Children.Add(Label(title, bold: true));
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
            Background = _theme.PanelAlt, CornerRadius = new CornerRadius(14), Margin = new Thickness(2),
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
        Text = text, Foreground = muted ? _theme.Muted : _theme.Text, FontSize = bold ? 12 : 11,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap
    };

    private Button Button(Func<string> label, Action action, Func<bool>? enabled = null, bool primary = false,
        Func<bool>? selected = null, Func<bool>? visible = null, IBrush? dot = null)
    {
        var text = Label("");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (dot is not null)
            content.Children.Add(new Border { Width = 6, Height = 6, Background = dot, CornerRadius = new CornerRadius(3),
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
            text.Foreground = primary ? _theme.AccentInk : active ? _theme.Accent : _theme.Text;
            button.IsEnabled = !_busy && (enabled?.Invoke() ?? true);
            button.IsVisible = visible?.Invoke() ?? true;
            UiTheme.StyleButton(button, primary ? _theme.Accent : active ? _theme.AccentTint : _theme.InputBg,
                text.Foreground, active ? _theme.AccentTintBorder : _theme.Border,
                fontSize: 11, radius: 12, padding: new Thickness(7, 4));
        }
    }

    private CheckBox Check(string label, Func<bool> get, Action<bool> set, Func<bool> enabled)
    {
        var box = new CheckBox { Content = label, Foreground = _theme.Text, FontSize = 11 };
        _refresh.Add(() => { box.IsChecked = get(); box.IsEnabled = enabled() && !_busy; });
        box.IsCheckedChanged += (_, _) => { if (!_sync) set(box.IsChecked == true); };
        return box;
    }

    private TextBox Number(Func<float> get, Action<float> set, Func<bool>? enabled = null, string suffix = "")
    {
        var box = new TextBox { FontSize = 11, Foreground = _theme.Text, Background = _theme.InputBg,
            BorderBrush = _theme.Border, Padding = new Thickness(5, 3), MinHeight = 25 };
        string Format() => get().ToString("0.##", CultureInfo.InvariantCulture) + suffix;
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
        slider.ValueChanged += (_, _) => { if (!_sync) set((float)slider.Value); };
        return Field(title, row);
    }

    private string[] Ops() => [T("合并", "Add"), T("减去", "Subtract"), T("交叉", "Intersect"), T("排除", "Exclude")];
    private bool HasSource() => _canvas.Source is not null;
    private bool Exportable() => HasSource() && _canvas.HasMask;

    private void RefreshCamera() { if (_zoom is not null) _zoom.Text = $"{_canvas.CamScale:P0}"; }

    private void Refresh()
    {
        if (_disposed) return;
        _sync = true;
        try
        {
            foreach (var update in _refresh) update();
            _shapeRows.IsEnabled = !_busy;
            RefreshCamera();
            RefreshShapeRows();
        }
        finally { _sync = false; }
    }

    private void RefreshShapeRows()
    {
        if (_shownActive == _canvas.ActiveShape && _shownShapes.SequenceEqual(_canvas.Shapes)) return;
        _shownActive = _canvas.ActiveShape;
        _shownShapes = _canvas.Shapes.ToArray();
        _shapeRows.Children.Clear();
        for (int i = 0; i < _shownShapes.Length; i++)
        {
            int index = i;
            var shape = _shownShapes[i];
            var brush = CutoutCanvasControl.OpBrushes[(int)shape.Operation];
            var select = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    Children =
                    {
                        new TextBlock { Text = new[] { "+", "−", "∩", "⊕" }[(int)shape.Operation], Foreground = brush },
                        Label(T($"路径 {i + 1} · {shape.Points.Count} 点", $"Path {i + 1} · {shape.Points.Count} pts"))
                    }
                }
            };
            bool active = i == _shownActive;
            var activeBackground = active ? _theme.AccentTint : _theme.InputBg;
            UiTheme.StyleButton(select, activeBackground, _theme.Text, active ? _theme.AccentTintBorder : _theme.Border,
                fontSize: 11, padding: new Thickness(5, 3));
            select.Click += (_, _) => _canvas.SelectShape(index);
            var op = new ComboBox { ItemsSource = Ops(), SelectedIndex = (int)shape.Operation, FontSize = 11,
                MinHeight = 26, Padding = new Thickness(5, 2) };
            op.SelectionChanged += (_, _) =>
            {
                if (!_sync && op.SelectedIndex >= 0) _canvas.SetShapeOperation(index, (PortraitMaskOperation)op.SelectedIndex);
            };
            var remove = new Button { Content = "×" };
            UiTheme.StyleButton(remove, _theme.InputBg, _theme.DangerText, _theme.Border, fontSize: 12, padding: new Thickness(5, 3));
            remove.Click += (_, _) => _canvas.RemoveShape(index);
            var row = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 3 };
            Grid.SetColumn(op, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(select);
            row.Children.Add(op);
            row.Children.Add(remove);
            _shapeRows.Children.Add(row);
        }
    }

    private static readonly string[] ImagePatterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.psd"];
    private static bool IsSupported(string name) => ImagePatterns.Contains("*" + Path.GetExtension(name).ToLowerInvariant());

    private async Task PickAsync()
    {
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

    private async Task LoadAsync(IStorageFile file)
    {
        if (_busy || _disposed || !IsSupported(file.Name)) return;
        SetBusy(true);
        try
        {
            await using var input = await file.OpenReadAsync();
            var bitmap = await Task.Run(async () =>
            {
                using var buffer = input.CanSeek ? null : new MemoryStream();
                if (buffer is not null) { await input.CopyToAsync(buffer); buffer.Position = 0; }
                var source = buffer ?? input;
                if (!file.Name.EndsWith(".psd", StringComparison.OrdinalIgnoreCase))
                    return BitmapDecodeCache.DecodeStreamBounded(source, 0);
                var rgba = PsdReader.ReadFlattened(source);
                using var image = AsImage(rgba);
                return SKBitmap.FromImage(image);
            });
            if (_disposed) { bitmap.Dispose(); return; }
            _fileName = file.Name;
            ReplaceSource(bitmap);
            Notify($"已加载 {file.Name}（{bitmap.Width} × {bitmap.Height} px）",
                $"Loaded {file.Name} ({bitmap.Width} × {bitmap.Height} px)");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetBusy(false); }
    }

    private void ReplaceSource(SKBitmap bitmap, PortraitMask? mask = null, int baseMode = 0)
    {
        _sourceReplaced = true;
        AspectX = AspectY = 1;
        _canvas.Rotation = 0;
        _canvas.FlipH = _canvas.FlipV = false;
        _canvas.DefaultFrame = null;
        _canvas.SetSource(bitmap, new(1, 0, 0), mask, baseMode);
    }

    private async Task TrimAsync()
    {
        if (_canvas.Source is not { } source || TopLevel.GetTopLevel(this) is not Window owner) return;
        var modes = new ComboBox
        {
            ItemsSource = new[] { T("透明像素", "Transparent Pixels"), T("左上角像素颜色", "Top Left Pixel Color"),
                T("右下角像素颜色", "Bottom Right Pixel Color") },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var edges = new[] { T("顶", "Top"), T("左", "Left"), T("底", "Bottom"), T("右", "Right") }
            .Select(s => new CheckBox { Content = s, IsChecked = true }).ToArray();
        var edgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var edge in edges) edgeRow.Children.Add(edge);
        var dialog = new Window
        {
            Title = T("裁切", "Trim"), Width = 340, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, Background = _theme.Bg,
            RequestedThemeVariant = owner.ActualThemeVariant
        };
        var cancel = new Button { Content = T("取消", "Cancel"), IsCancel = true };
        var confirm = new Button { Content = T("确定", "OK"), IsDefault = true };
        UiTheme.StyleButton(cancel, _theme.InputBg, _theme.Text, _theme.Border);
        UiTheme.StyleButton(confirm, _theme.Accent, _theme.AccentInk, _theme.AccentTintBorder);
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children = { Field(T("基于", "Based On"), modes), Field(T("裁切边缘", "Trim Away"), edgeRow), Pair(cancel, confirm) }
        };
        if (!await dialog.ShowDialog<bool>(owner) || _disposed) return;
        int mode = modes.SelectedIndex;
        var selected = edges.Select(edge => edge.IsChecked == true).ToArray();
        SetBusy(true);
        try
        {
            var rect = await Task.Run(() => CutoutRaster.TrimBounds(source, mode, selected[0], selected[1], selected[2], selected[3]));
            if (_disposed) return;
            if (rect.IsEmpty)
            {
                Notify("未检测到可保留的像素", "No pixels would remain after trimming");
                return;
            }
            if (rect.Width == source.Width && rect.Height == source.Height)
            {
                Notify("没有需要裁切的边缘", "No matching edges to trim");
                return;
            }
            using var subset = new SKBitmap();
            if (!source.ExtractSubset(subset, rect)) throw new InvalidOperationException("Unable to crop source image.");
            var mask = _canvas.Mask;
            if (mask.UseDefaultFrame)
            {
                var frame = _canvas.DefaultFrame!.Value;
                MaskAnchor P(float x, float y) => new(x, y, x, y, x, y);
                var frameShape = new PortraitMaskShape(PortraitMaskOperation.Add, true,
                    [P(frame.Left, frame.Top), P(frame.Right, frame.Top), P(frame.Right, frame.Bottom), P(frame.Left, frame.Bottom)]);
                mask = mask with { UseDefaultFrame = false, Shapes = [frameShape, .. mask.Shapes] };
            }
            ReplaceSource(subset.Copy(), mask, mask.StartOpaque ? 1 : 0);
            _canvas.ToggleTransform();
            Notify($"裁切完成：{rect.Width} × {rect.Height} px", $"Trimmed to {rect.Width} × {rect.Height} px");
        }
        catch (Exception ex) { Report(ex); }
        finally { SetBusy(false); }
    }

    private async Task ApplyAsync(bool includeBackground)
    {
        if (_busy || !HasSource()) return;
        _canvas.FinishTransform(true);
        _canvas.ClosePath();
        if (!_sourceReplaced && !includeBackground)
        {
            var transform = _canvas.Transform;
            MaskApplied?.Invoke(_canvas.HasMask ? _canvas.Mask : null,
                transform.Scale == InitialTransform.Scale ? null : transform.Scale,
                transform.X == InitialTransform.X ? null : transform.X,
                transform.Y == InitialTransform.Y ? null : transform.Y);
            return;
        }

        SetBusy(true);
        try
        {
            var baked = await BakeAsync(includeBackground);
            var bytes = await Task.Run(() => (EncodePng(baked.Character),
                baked.Background is { } bg ? EncodePng(bg) : null));
            if (!_disposed) CutoutBakedApplied?.Invoke(bytes.Item1, bytes.Item2, _fileName, includeBackground);
        }
        catch (Exception ex) { Report(ex); }
        finally { SetBusy(false); }
    }

    private async Task ExportAsync(bool psd)
    {
        if (_busy || !Exportable()) return;
        SetBusy(true);
        try
        {
            var extension = psd ? "psd" : "png";
            string name = Path.GetFileNameWithoutExtension(_fileName);
            var file = await _storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = psd ? T("导出双层 PSD", "Export Two-Layer PSD") : T("导出人物 PNG", "Export Character PNG"),
                DefaultExtension = extension, SuggestedFileName = $"{name}-cutout.{extension}",
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }]
            });
            if (file is null || _disposed) return;
            var baked = await BakeAsync(psd);
            if (_disposed) return;
            await using var output = await file.OpenWriteAsync();
            string copy = name + T(" 拷贝", " Copy");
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

    private Task<(RgbaBuffer Character, RgbaBuffer? Background)> BakeAsync(bool includeBackground)
    {
        var source = _canvas.Source!;
        var rect = _canvas.SourceRect;
        var mask = _canvas.HasMask ? _canvas.Mask : null;
        var frame = _canvas.DefaultFrame;
        float rotation = _canvas.Rotation;
        bool flipH = _canvas.FlipH, flipV = _canvas.FlipV;
        return Task.Run(() => CutoutRaster.Bake(source, _docW, _docH, rect, mask, frame, rotation, flipH, flipV, includeBackground));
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
        _canvas.IsEnabled = !busy;
        if (_disposed && !busy) _canvas.Dispose();
        else Refresh();
    }

    private void Report(Exception ex)
    {
        if (!_disposed) Notify($"抠图工作台操作失败：{ex.Message}", $"Cutout Studio operation failed: {ex.Message}");
    }

}
