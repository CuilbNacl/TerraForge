using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private CanvasPreferences _canvasPrefs = new();
    private CanvasFace _face;
    private readonly Button _viewButton = new() { Focusable = false };
    private readonly Border _navigatorHost = new() { CornerRadius = UiMetrics.Toolbar, BorderThickness = new(1),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(10) };
    private CanvasNavigator _navigator = null!;
    private readonly Border _quickBar = new() { CornerRadius = UiMetrics.Toolbar, BorderThickness = new(1),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Padding = new(3), Margin = new(0,0,0,3) };
    private readonly TextBlock _transformText = new() { FontSize = UiTypography.Body, FontWeight = FontWeight.SemiBold };
    private readonly Border _transformInfo = new() { IsVisible = false, CornerRadius = UiMetrics.Tile, Padding = new(9,5),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private (TemplateDefinition Template, bool Hole)? _guideSource;
    private bool CanPair => _backBitmap != null;

    private void ConfigureCanvasView()
    {
        _navigator = new CanvasNavigator
        {
            Overlay = _overlay, Source = back => back ? _backBitmap : _bitmap,
            Pan = delta =>
            {
                if (_stagePointer != null || _proof.IsVisible) return;
                _stageWheel.Stop();
                _stagePanTransform.X += delta.X;
                _stagePanTransform.Y += delta.Y;
                _stageOuter.Focus();
                SyncOverlay();
            }
        };
        _navigator.PointerCaptureLost += (_, _) => UpdateQuickTools();
        _navigatorHost.Child = _navigator;
        _transformInfo.Child = _transformText;
        _cardsHost.Children.Add(_navigatorHost);
        _cardsHost.Children.Add(_quickBar);
        _cardsHost.Children.Add(_transformInfo);
        _viewButton.Click += (_, _) => ShowCanvasView(_viewButton);
    }

    private void SetFace(CanvasFace face)
    {
        if (LayoutBusy || _proof.IsVisible || _activeTab != PreviewTab.Cards) return;
        _position.Text = "";
        _face = CanPair ? face : CanvasFace.Both;
        ApplyFaces();
        ResetStageCamera();
        _stageOuter.Focus();
    }

    private void ApplyFaces()
    {
        if (!CanPair) _face = CanvasFace.Both;
        _frontFrame.IsVisible = _face != CanvasFace.Back;
        _backFrame.IsVisible = CanPair && _face != CanvasFace.Front;
        if (_stageSelection != StageSelection.None && !FaceVisible(SelectedBack))
            _stageSelection = StageSelection.None;
        UpdateCardFitSize();
        UpdateModePillsStyle();
        UpdateCanvasLabel();
        UpdatePrintGuides();
        _navigator.InvalidateVisual();
    }

    private bool FaceVisible(bool back) => back ? _backFrame.IsVisible : _frontFrame.IsVisible;
    private bool SelectedBack => _stageSelection == StageSelection.BackPortrait ||
        _stageSelection == StageSelection.Logo && _logoOnBack;

    private void UpdateCanvasLabel()
    {
        _viewButton.Content = _face switch
        {
            CanvasFace.Front => PT("仅正面 ▾", "Front ▾"),
            CanvasFace.Back => PT("仅背面 ▾", "Back ▾"),
            _ => PT("画布视图 ▾", "View ▾")
        };
        ToolTip.SetTip(_viewButton, PT("双击卡面切换单面与双面 · 导航器、滚轮、底色和印刷线",
            "Double-click a card to isolate or restore · Navigator, wheel, background and print guides"));
        _stageHint.Text = _canvasPrefs.WheelZoom ? PT("滚轮缩放视图 · 空格+拖动平移", "Scroll zoom · Space+Drag pan")
            : PT("Alt+滚轮缩放视图 · 空格+拖动平移", "Alt+Scroll zoom · Space+Drag pan");
    }

    private void ApplyCanvasView()
    {
        UpdateCanvasLabel();
        _theme.StyleViewMenu(_viewButton);
        _navigatorHost.Background = _quickBar.Background = _theme.Panel;
        _navigatorHost.BorderBrush = _quickBar.BorderBrush = _theme.Border;
        _theme.StyleReadout(_transformText);
        _theme.StyleReadout(_zoomReadout);
        _theme.StyleReadout(_position);
        _transformInfo.CornerRadius = _theme.FrameRadius(UiMetrics.Tile);
        _transformInfo.Background = _theme.Editor.TransformBackground;
        _transformText.Foreground = Brushes.White;
        ToolTip.SetTip(_navigatorHost, PT("点击或拖动缩略图定位画布", "Click or drag to pan the viewport"));
        _navigatorHost.IsVisible = _canvasPrefs.Navigator;
        _cardsHost.Background = _canvasPrefs.Background switch
        {
            CanvasBackdrop.Graphite => Brush.Parse("#24282E"), CanvasBackdrop.Grey => Brush.Parse("#848484"),
            CanvasBackdrop.White => Brushes.White, CanvasBackdrop.Black => Brushes.Black, _ => _theme.Editor.InstrumentGrid
        };
        var ink = _canvasPrefs.Background switch
        {
            CanvasBackdrop.White => Brushes.Black,
            CanvasBackdrop.Theme => _theme.Muted,
            _ => Brushes.White
        };
        _frontCardLabel.Foreground = _backCardLabel.Foreground = ink;
        _frontCardTag.Foreground = _canvasPrefs.Background == CanvasBackdrop.Theme ? _theme.Accent : ink;
        _overlay.ShowRegistration = _canvasPrefs.Background == CanvasBackdrop.Theme;
        _overlay.InvalidateVisual();
        _navigator.InvalidateVisual();
        BuildQuickTools();
        UpdatePrintGuides();
    }

    private void SetCanvasPreferences(CanvasPreferences prefs)
    {
        _stageWheel.Stop();
        _canvasPrefs = prefs;
        ApplyCanvasView();
        QueuePreferences();
    }

    private void UpdatePrintGuides()
    {
        if (_overlay.PrintLines != PrintLines.None && _selectedTemplate is { } t && CanvasPrintGuides.Known(t))
        {
            var source = (t, _npHoleBox.IsChecked == true);
            if (_guideSource != source)
            {
                _overlay.PrintGuides = new(t, source.Item2);
                _guideSource = source;
            }
        }
        else
        {
            _overlay.PrintGuides = null;
            _guideSource = null;
        }
        _overlay.InvalidateVisual();
    }

    private void ShowCanvasView(Button owner)
    {
        if (LayoutBusy) return;
        var body = new StackPanel { Width = 264, Spacing = 4 };
        var fly = new Flyout { Content = new WheelScrollViewer { Content = body, MaxHeight = 468 } };
        if (_theme.IsIndustrial) body.Children.Add(_theme.PopupHeading(new TextBlock { Text = PT("画布视图", "Canvas view") }, "2D"));
        void Heading(string title) => body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold,
            Margin = new(0, 5, 0, 1), FontSize = UiTypography.Body });
        void Choice(string[] names, int index, Action<int> select)
        {
            var row = EditorMenus.Row();
            for (int i = 0; i < names.Length; i++)
            {
                int id = i;
                var button = new Button { Content = names[i] };
                StyleModePill(button, i == index);
                button.Click += (_, _) =>
                {
                    select(id);
                    for (int j = 0; j < row.Children.Count; j++) StyleModePill((Button)row.Children[j], j == id);
                };
                row.Children.Add(button);
            }
            body.Children.Add(row);
        }
        void Toggle(string title, bool initial, Action<bool> toggle)
        {
            var check = new CheckBox { Content = title, IsChecked = initial, FontSize = UiTypography.Body, MinHeight = 24 };
            check.IsCheckedChanged += (_, _) => toggle(check.IsChecked == true);
            body.Children.Add(check);
        }
        if (CanPair)
            Choice([PT("正反面","Both"), PT("仅正面","Front"), PT("仅背面","Back")], (int)_face,
                i => { fly.Hide(); SetFace((CanvasFace)i); });
        Toggle(PT("画布导航器","Navigator"), _canvasPrefs.Navigator, v => SetCanvasPreferences(_canvasPrefs with { Navigator = v }));
        Toggle(PT("选中对象快捷栏","Selection toolbar"), _canvasPrefs.QuickTools, v => SetCanvasPreferences(_canvasPrefs with { QuickTools = v }));
        Toggle(PT("选中后定位属性","Reveal selected properties"), _canvasPrefs.LocateProperties,
            v => SetCanvasPreferences(_canvasPrefs with { LocateProperties = v }));
        Heading(PT("鼠标滚轮 · Alt 临时切换", "Wheel · Alt to swap"));
        Choice([PT("平移","Pan"), PT("缩放视图","Zoom view")], _canvasPrefs.WheelZoom ? 1 : 0,
            i => SetCanvasPreferences(_canvasPrefs with { WheelZoom = i == 1 }));
        Toggle(PT("反转滚轮方向","Reverse wheel"), _canvasPrefs.ReverseWheel, v => SetCanvasPreferences(_canvasPrefs with { ReverseWheel = v }));
        Heading(PT("画布底色","Canvas background"));
        Choice([PT("默认","Auto"), PT("深灰","Dark"), PT("灰","Grey"), PT("白","White"), PT("黑","Black")],
            (int)_canvasPrefs.Background, i => SetCanvasPreferences(_canvasPrefs with { Background = (CanvasBackdrop)i }));
        Heading(PT("印刷参考 · 不导出","Print guides · preview only"));
        if (CanvasPrintGuides.Known(_selectedTemplate))
        {
            void Line(PrintLines line, string label)
            {
                Toggle(label, _overlay.PrintLines.HasFlag(line), on =>
                {
                    _overlay.PrintLines = on ? _overlay.PrintLines | line : _overlay.PrintLines & ~line;
                    UpdatePrintGuides();
                });
            }
            var mm = CanvasPrintGuides.MarginMm;
            Line(PrintLines.Cut, PT("粉色 · 刀线与挂孔","Pink · Die cut and holes"));
            Line(PrintLines.Bleed, PT($"橙色 · 出血参考 +{mm} mm",$"Orange · Bleed +{mm} mm"));
            Line(PrintLines.Safe, PT($"绿色 · 安全参考 −{mm} mm",$"Green · Safe −{mm} mm"));
        }
        else body.Children.Add(new TextBlock { Text = PT("此模板无已知刀线","No known die for this template") });
        fly.ShowMenuAt(owner);
    }

    private readonly TranslateTransform _readoutTransform = new();

    private void UpdateTransformReadout(Point point)
    {
        var (x, y, scale) = StageFields();
        string value = _activeHandle switch
        {
            TransformHandle.Body => $"X {StageOffset(x):0.#;−0.#;0}   Y {StageOffset(y):0.#;−0.#;0}",
            TransformHandle.Rotate => $"{_overlay.PortraitRotationDeg:0.#}°",
            _ when IsPortraitGesture && (Math.Abs(_portraitScaleX - 1) > .001 || Math.Abs(_portraitScaleY - 1) > .001) =>
                $"X {scale.Value * _portraitScaleX * 100:0.#}%   Y {scale.Value * _portraitScaleY * 100:0.#}%",
            _ => $"{scale.Value * 100:0.#}%"
        };
        string Target(double p, int extent) => Math.Abs(p - extent / 2d) < .001 ? PT("中心", "Center") :
            p == 0 || p == extent ? PT("边缘", "Edge") : PT("基准线", "Guide");
        if (_overlay.ActiveSnapV is { } v) value += $"   X · {Target(v, _overlay.DocW)}";
        if (_overlay.ActiveSnapH is { } h) value += $"   Y · {Target(h, _overlay.DocH)}";
        _transformText.Text = value;
        _transformText.Foreground = _overlay.ActiveSnapV != null || _overlay.ActiveSnapH != null ? (_theme.IsIndustrial ? _theme.Signal : Brushes.Gold) : Brushes.White;
        _transformInfo.IsVisible = true;
        _transformInfo.Measure(Size.Infinity);
        var size = _transformInfo.DesiredSize;
        double left = point.X + 16 + size.Width <= _cardsHost.Bounds.Width ? point.X + 16 : point.X - size.Width - 16;
        double top = point.Y > size.Height + 24 ? point.Y - size.Height - 12 : point.Y + 18;
        _readoutTransform.X = Math.Clamp(left, 4, Math.Max(4, _cardsHost.Bounds.Width - size.Width - 4));
        _readoutTransform.Y = Math.Clamp(top, 4, Math.Max(4, _cardsHost.Bounds.Height - size.Height - 4));
        _transformInfo.RenderTransform = _readoutTransform;
    }

    private void RevealProperties()
    {
        if (!_canvasPrefs.LocateProperties || !_sidebarPanel.IsVisible || _stageSelection == StageSelection.None) return;
        var selected = _stageSelection;
        bool logo = selected == StageSelection.Logo;
        var group = logo ? Group.Text : Group.Media;
        if (!_groups[group].Body.IsVisible)
        {
            _layout = logo ? _layout with { Text = true } : _layout with { Media = true };
            RefreshGroups();
            QueuePreferences();
        }
        var target = logo ? (_brandSection.IsVisible ? _brandSection : _logoTransformSection)
            : selected == StageSelection.BackPortrait ? _backImgTransformSection : _portraitEditor;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && _activeTab == PreviewTab.Cards && _stageSelection == selected && target.IsEffectivelyVisible)
                target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
