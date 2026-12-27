using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Merch.Core;
using Merch.Rendering;
using Merch.Viewport3D;

namespace Merch.Desktop.Avalonia;

internal enum AcrylicBgMode { Contour, Solid, Transparent, Image }

/// <summary>
/// Full v1.6-parity inline 3D Acrylic Studio featuring:
/// - Exact two-row toolbar matching Figure 5 (dual/front/back, presets, thickness, sync rotation, front/back angles,
///   backdrop distance, light angle, brightness, contour/solid/transparent/custom BG, light/dark contour tone,
///   auto-rotate, Transparent PNG &amp; 3D Promo PNG exports)
/// - Luminance-adaptive Light &amp; fixed 12% Dark topographic contour background (topo-bg.svg)
/// - GPU GL FBO exports guaranteeing 100% visual consistency with viewport preview (CPU fallback if GL unavailable)
/// - Hit-testable _viewport Border owning ALL pointer/wheel/pan events cleanly
/// </summary>
internal sealed class Acrylic3DView : UserControl
{
    private readonly AcrylicGlControl _glControl = new();
    private readonly AcrylicSoftwareRenderer _cpuRenderer = new();
    private readonly Image _bgImage = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
    private readonly Image _cpuImage = new() { Stretch = Stretch.Uniform, IsVisible = false, IsHitTestVisible = false };
    private readonly Border _toolbar = new() { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 8) };
    private readonly Border _viewport = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), ClipToBounds = true, Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly TextBlock _hintPill = new() { FontSize = 11, Padding = new Thickness(10, 4) };
    private readonly Border _hintBorder = new() { CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10), IsHitTestVisible = false };

    // Row 1 controls
    private readonly Button _modeDual = new();
    private readonly Button _modeFront = new();
    private readonly Button _modeBack = new();
    private readonly Button _presetHero = new();
    private readonly Button _presetEdge = new();
    private readonly Button _presetFlat = new();
    private readonly Slider _thicknessSlider = new() { Minimum = 1.0, Maximum = 10.0, Value = 4.0, Width = 84, TickFrequency = 0.5, IsSnapToTickEnabled = true };
    private readonly TextBlock _thicknessLbl = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _syncBtn = new();
    private readonly Slider _frontAngleSlider = new() { Minimum = 0, Maximum = 360, Value = 0, Width = 78 };
    private readonly TextBlock _frontAngleLbl = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _backAngleSlider = new() { Minimum = 0, Maximum = 360, Value = 0, Width = 78 };
    private readonly TextBlock _backAngleLbl = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _backdropSlider = new() { Minimum = 1, Maximum = 40, Value = 8, Width = 78 };
    private readonly TextBlock _backdropLbl = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _lightSlider = new() { Minimum = 0, Maximum = 360, Value = 135, Width = 78 };
    private readonly TextBlock _lightLbl = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _brightSlider = new() { Minimum = 20, Maximum = 140, Value = 30, Width = 78 };
    private readonly TextBlock _brightLbl = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<TextBox> _sliderBoxes = [];
    private TextBox? _backAngleBox;

    // Row 2 controls
    private readonly Button _bgContourBtn = new();
    private readonly Button _bgSolidBtn = new();
    private readonly Button _bgTransBtn = new();
    private readonly Button _bgCustomBtn = new();
    private readonly Button _toneLightBtn = new();
    private readonly Button _toneDarkBtn = new();
    private readonly Button _autoRotBtn = new();
    private readonly Button _exportTransBtn = new() { IsEnabled = false };
    private readonly Button _exportPromoBtn = new() { IsEnabled = false };
    private readonly TextBlock _backendText = new() { FontSize = 10.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _backendBadge = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusInline = new() { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };

    // Grouped pill boxes for styling
    private Border _layoutBox = null!;
    private Border _bgBox = null!;
    private Border _toneBox = null!;

    // State
    private RenderResult? _source;
    private string _assetsRoot = "";
    private string _themeHex = "#dce16a";
    private bool _nameplateHasHole = true;
    private bool _english;
    private UiTheme _theme;
    private bool _useCpuFallback;
    private bool _exporting;
    private bool _syncAngles = true;
    private bool _autoRotate;
    private bool _darkTone = true;
    private AcrylicLayoutMode _layoutMode = AcrylicLayoutMode.Dual;
    private AcrylicBgMode _bgMode = AcrylicBgMode.Contour;
    private string _solidBgHex = "#f1f5f9";
    private byte[]? _customBgBytes;
    private WriteableBitmap? _bgBitmap;
    private WriteableBitmap? _cpuBitmap;
    private CancellationTokenSource? _cpuCts;
    private readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private ContourMeshBuilder.AcrylicSlabMesh? _currentMesh;
    private AcrylicTexturePrep.SandwichTextures? _currentSandwich;
    private string? _initializedTemplateId;
    private int _prepRev;
    private int _readyRev;
    private int _bgRev;

    // Camera state shared across GPU, CPU fallback, and FBO export
    private float _camYaw = 0.09f; // Hero 5° right azimuth matching v1.6!
    private float _camPitch = 0.04f;
    private float _camDistance = 240f;
    private float _panX, _panY;
    private bool _dragging;
    private bool _panning;
    private bool _spacePressed;
    private Point _lastPos;
    private bool _suppressUi;

    public Acrylic3DView(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;
        _darkTone = !theme.IsLight;
        _backendBadge.Child = _backendText;
        _hintBorder.Child = _hintPill;

        _layoutBox = MakeGroup(_modeDual, _modeFront, _modeBack);
        _bgBox = MakeGroup(_bgContourBtn, _bgSolidBtn, _bgTransBtn, _bgCustomBtn);
        _toneBox = MakeGroup(_toneLightBtn, _toneDarkBtn);

        var row1 = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row1.Children.Add(_layoutBox);
        row1.Children.Add(_presetHero);
        row1.Children.Add(_presetEdge);
        row1.Children.Add(_presetFlat);
        row1.Children.Add(Pair(_thicknessLbl, _thicknessSlider, v => $"{v:0.0}", width: 42));
        row1.Children.Add(_syncBtn);
        row1.Children.Add(Pair(_frontAngleLbl, _frontAngleSlider, v => $"{Math.Round(v):0}", width: 42));
        row1.Children.Add(Pair(_backAngleLbl, _backAngleSlider, v => $"{Math.Round(v):0}", width: 42));
        _backAngleBox = _sliderBoxes[^1];
        row1.Children.Add(Pair(_backdropLbl, _backdropSlider, v => $"{Math.Round(v):0}", width: 40));
        row1.Children.Add(Pair(_lightLbl, _lightSlider, v => $"{Math.Round(v):0}", width: 42));
        row1.Children.Add(Pair(_brightLbl, _brightSlider, v => $"{Math.Round(v):0}", width: 42));

        var row2 = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row2.Children.Add(_bgBox);
        row2.Children.Add(_toneBox);
        row2.Children.Add(_autoRotBtn);
        row2.Children.Add(_exportTransBtn);
        row2.Children.Add(_exportPromoBtn);
        row2.Children.Add(_backendBadge);
        row2.Children.Add(_statusInline);

        var barStack = new StackPanel { Spacing = 6, Children = { row1, row2 } };
        _toolbar.Child = barStack;

        var host = new Grid { IsHitTestVisible = false };
        host.Children.Add(_bgImage);
        host.Children.Add(_glControl);
        host.Children.Add(_cpuImage);
        host.Children.Add(_hintBorder);
        _viewport.Child = host;

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(_toolbar);
        var pad = new Grid { Margin = new Thickness(12) };
        pad.Children.Add(_viewport);
        Grid.SetRow(pad, 1);
        root.Children.Add(pad);
        Content = root;

        WireEvents();
        ApplyThemeAndLanguage(theme, english);
        UpdateLabels();
        UpdateActiveStyles();
    }

    private static Border MakeGroup(params Button[] btns)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var b in btns) sp.Children.Add(b);
        return new Border { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Padding = new Thickness(2), Child = sp };
    }

    private Control Pair(TextBlock lbl, Slider slider, Func<double, string> format, double width = 44)
    {
        var box = UiTheme.CreateEditableSliderBox(slider, format, displayScale: 1.0, width: width, fontSize: 10.5);
        _sliderBoxes.Add(box);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { lbl, box, slider } };
    }

    private void WireEvents()
    {
        // Track Space key for panning (ignore interactive controls so Space still activates buttons/toggles!)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Space && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not (TextBox or Button or CheckBox or ComboBox or ListBox or Slider))
                _spacePressed = true;
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Space) _spacePressed = false; }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        LostFocus += (_, _) => _spacePressed = false;
        DetachedFromVisualTree += (_, _) =>
        {
            _detached = true;
            Interlocked.Increment(ref _prepRev);
            _spacePressed = false;
            _autoTimer.Stop();
            _cpuCts?.Cancel();
            _cpuCts?.Dispose();
            _cpuCts = null;
            _bgImage.Source = null;
            _bgBitmap?.Dispose(); _bgBitmap = null;
            _cpuImage.Source = null;
            _cpuBitmap?.Dispose(); _cpuBitmap = null;
        };
        AttachedToVisualTree += (_, _) => _detached = false;

        _viewport.Focusable = true;
        _viewport.FocusAdorner = null;
        _viewport.PointerPressed += (_, e) =>
        {
            _viewport.Focus();
            var props = e.GetCurrentPoint(_viewport).Properties;
            if (props.IsMiddleButtonPressed || (_spacePressed && props.IsLeftButtonPressed))
            {
                _panning = true;
                _lastPos = e.GetPosition(_viewport);
                e.Pointer.Capture(_viewport);
                e.Handled = true;
                return;
            }
            if (!props.IsLeftButtonPressed) return;
            _dragging = true;
            _lastPos = e.GetPosition(_viewport);
            e.Pointer.Capture(_viewport);
            e.Handled = true;
        };
        _viewport.PointerMoved += (_, e) =>
        {
            if (!_dragging && !_panning) return;
            var pos = e.GetPosition(_viewport);
            var d = pos - _lastPos;
            _lastPos = pos;
            if (_panning)
            {
                float panScale = _camDistance * 0.0014f;
                _panX -= (float)d.X * panScale;
                _panY += (float)d.Y * panScale;
            }
            else
            {
                _camYaw -= (float)d.X * 0.010f;
                _camPitch = Math.Clamp(_camPitch + (float)d.Y * 0.010f, -1.30f, 1.30f);
            }
            PushCamera(isDragging: true);
            e.Handled = true;
        };
        _viewport.PointerReleased += (_, e) =>
        {
            if (!_dragging && !_panning) return;
            _dragging = _panning = false;
            e.Pointer.Capture(null);
            if (_useCpuFallback) RenderCpuFallback(768);
            e.Handled = true;
        };
        _viewport.PointerCaptureLost += (_, _) =>
        {
            _dragging = _panning = false;
            if (_useCpuFallback) RenderCpuFallback(768);
        };
        _viewport.PointerWheelChanged += (_, e) =>
        {
            _camDistance = Math.Clamp(_camDistance * (e.Delta.Y > 0 ? 0.90f : 1.11f), 55f, 1400f);
            PushCamera(isDragging: false);
            e.Handled = true;
        };

        _glControl.FallbackRequired += () =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _useCpuFallback = true;
                _glControl.IsVisible = false;
                _cpuImage.IsVisible = true;
                UpdateBackendBadge();
                RenderCpuFallback(768);
            });
        };

        // Row 1 buttons
        _modeDual.Click += (_, _) => { _layoutMode = AcrylicLayoutMode.Dual; SetPreset("hero"); UpdateActiveStyles(); PushParams(); };
        _modeFront.Click += (_, _) => { _layoutMode = AcrylicLayoutMode.Front; SetPreset("hero"); UpdateActiveStyles(); PushParams(); };
        _modeBack.Click += (_, _) => { _layoutMode = AcrylicLayoutMode.Back; SetPreset("hero"); UpdateActiveStyles(); PushParams(); };
        _presetHero.Click += (_, _) => { SetPreset("hero"); };
        _presetEdge.Click += (_, _) => { SetPreset("edge"); };
        _presetFlat.Click += (_, _) => { SetPreset("flat"); };
        _syncBtn.Click += (_, _) =>
        {
            _syncAngles = !_syncAngles;
            if (_syncAngles) { _suppressUi = true; _backAngleSlider.Value = _frontAngleSlider.Value; _suppressUi = false; }
            _backAngleSlider.IsEnabled = !_syncAngles;
            if (_backAngleBox is not null) _backAngleBox.IsEnabled = !_syncAngles;
            UpdateActiveStyles();
            UpdateLabels();
            PushParams();
        };

        _thicknessSlider.ValueChanged += (_, _) => { if (!_suppressUi) { UpdateLabels(); RebuildMeshForThickness(); } };
        _frontAngleSlider.ValueChanged += (_, _) =>
        {
            if (_suppressUi) return;
            if (_syncAngles) { _suppressUi = true; _backAngleSlider.Value = _frontAngleSlider.Value; _suppressUi = false; }
            UpdateLabels();
            PushParams();
        };
        _backAngleSlider.ValueChanged += (_, _) => { if (!_suppressUi) { UpdateLabels(); PushParams(); } };
        _backdropSlider.ValueChanged += (_, _) => { if (!_suppressUi) { UpdateLabels(); PushParams(); } };
        _lightSlider.ValueChanged += (_, _) => { if (!_suppressUi) { UpdateLabels(); PushParams(); } };
        _brightSlider.ValueChanged += (_, _) => { if (!_suppressUi) { UpdateLabels(); PushParams(); } };

        // Row 2 buttons
        _bgContourBtn.Click += (_, _) => { _bgMode = AcrylicBgMode.Contour; UpdateActiveStyles(); RefreshBackground(); PushParams(); };
        _bgSolidBtn.Click += (_, _) => { _bgMode = AcrylicBgMode.Solid; UpdateActiveStyles(); RefreshBackground(); PushParams(); };
        _bgTransBtn.Click += (_, _) => { _bgMode = AcrylicBgMode.Transparent; UpdateActiveStyles(); RefreshBackground(); PushParams(); };
        _bgCustomBtn.Click += async (_, _) => await PickCustomBackgroundAsync();
        _toneLightBtn.Click += (_, _) => { _darkTone = false; _bgMode = AcrylicBgMode.Contour; UpdateActiveStyles(); RefreshBackground(); PushParams(); };
        _toneDarkBtn.Click += (_, _) => { _darkTone = true; _bgMode = AcrylicBgMode.Contour; UpdateActiveStyles(); RefreshBackground(); PushParams(); };

        _autoRotBtn.Click += (_, _) =>
        {
            _autoRotate = !_autoRotate;
            if (_autoRotate) _autoTimer.Start(); else _autoTimer.Stop();
            UpdateActiveStyles();
        };
        _autoTimer.Tick += (_, _) =>
        {
            if (!_autoRotate || !IsVisible) return;
            _suppressUi = true;
            double f = (_frontAngleSlider.Value + 0.6) % 360.0;
            double b = _syncAngles ? f : (_backAngleSlider.Value + 0.6) % 360.0;
            _frontAngleSlider.Value = f;
            _backAngleSlider.Value = b;
            _suppressUi = false;
            UpdateLabels();
            PushParams();
        };

        _exportTransBtn.Click += async (_, _) => await ExportPngAsync(transparent: true);
        _exportPromoBtn.Click += async (_, _) => await ExportPngAsync(transparent: false);
    }

    private void SetPreset(string preset)
    {
        _panX = _panY = 0f;
        float dist = ComputeFitDistance();
        if (preset == "hero")
        {
            _camYaw = 0.09f; // 5° right azimuth (tilts slightly left like v1.6)
            _camPitch = 0.04f;
            _camDistance = dist;
        }
        else if (preset == "edge")
        {
            _camYaw = 0.56f;
            _camPitch = 0.14f;
            _camDistance = dist * 0.92f;
        }
        else
        {
            _camYaw = 0f;
            _camPitch = 0f;
            _camDistance = dist * 0.96f;
        }
        PushCamera(false);
    }

    private float ComputeFitDistance()
    {
        if (_source is null) return 240f;
        float wMm = (float)(_source.Template.ArtboardW * ContourMeshBuilder.PtToMm);
        float hMm = (float)(_source.Template.ArtboardH * ContourMeshBuilder.PtToMm);
        bool isStacked = _source.Template.Id is "card" or "nameplate";
        float sceneW = _layoutMode == AcrylicLayoutMode.Dual ? (isStacked ? wMm : wMm * 2.15f) : wMm;
        float sceneH = _layoutMode == AcrylicLayoutMode.Dual ? (isStacked ? hMm * 2.15f : hMm) : hMm;

        float aspect = _viewport.Bounds.Height > 1 ? (float)(_viewport.Bounds.Width / _viewport.Bounds.Height) : 1.55f;
        float tanHalf = MathF.Tan(32f * MathF.PI / 360f);
        float dV = (sceneH * 0.5f) / (tanHalf * 0.80f);
        float dH = (sceneW * 0.5f) / (tanHalf * MathF.Max(0.5f, aspect) * 0.80f);
        return Math.Clamp(MathF.Max(dV, dH) + 12f, 80f, 1400f);
    }

    private void RebuildMeshForThickness()
    {
        if (_source is null) return;
        float tMm = (float)_thicknessSlider.Value;
        var src = _source;
        bool hole = _nameplateHasHole;
        int myRev = Interlocked.Increment(ref _prepRev);
        _ = Task.Run(() =>
        {
            var contour = TemplateContours.ForTemplate(src.Template.Id, (float)src.Template.ArtboardW, (float)src.Template.ArtboardH, hole, tMm, src.Template.ContourId);
            var mesh = ContourMeshBuilder.Build(contour, tMm);
            var sandwich = AcrylicTexturePrep.Prepare(src, 1536, tMm);
            Dispatcher.UIThread.Post(() =>
            {
                if (myRev != _prepRev) return;
                _currentMesh = mesh;
                _currentSandwich = sandwich;
                _glControl.SetScene(src.Template.Id, mesh, sandwich, tMm);
                Volatile.Write(ref _readyRev, myRev);
                PushParams();
            });
        });
    }

    private void PushCamera(bool isDragging)
    {
        if (_useCpuFallback) RenderCpuFallback(isDragging ? 384 : 768);
        else _glControl.SetCamera(_camYaw, _camPitch, _camDistance, _panX, _panY);
    }

    private void PushParams()
    {
        float exposure = (float)(_brightSlider.Value / 50.0); // 50% slider => 1.0 neutral studio gain
        bool showShadow = _bgMode != AcrylicBgMode.Transparent;
        _glControl.SetParams(_layoutMode, (float)_thicknessSlider.Value, (float)_backdropSlider.Value,
            (float)_frontAngleSlider.Value, (float)_backAngleSlider.Value, (float)_lightSlider.Value, exposure, showShadow);
        if (_useCpuFallback) RenderCpuFallback(768);
    }

    public void ApplyThemeAndLanguage(UiTheme theme, bool english)
    {
        _theme = theme;
        _english = english;
        _toolbar.Background = theme.Panel;
        _toolbar.BorderBrush = theme.Border;
        _viewport.BorderBrush = theme.Border;
        _hintBorder.Background = new SolidColorBrush(Color.FromArgb(190, 15, 19, 26));
        _hintPill.Foreground = Brush.Parse("#e2e8f0");
        _hintPill.Text = I18n.T(english,
            "左键拖拽 360° 旋转 · 滚轮缩放 · 按住空格+左键（或中键）平移",
            "Left-drag to orbit · Scroll to zoom · Space/Middle drag to pan");

        foreach (var box in new[] { _layoutBox, _bgBox, _toneBox })
        {
            box.Background = theme.InputBg;
            box.BorderBrush = theme.Border;
        }
        foreach (var l in new[] { _thicknessLbl, _frontAngleLbl, _backAngleLbl, _backdropLbl, _lightLbl, _brightLbl, _statusInline })
            l.Foreground = theme.Muted;
        foreach (var sb in _sliderBoxes)
            UiTheme.StyleSliderBox(sb, theme);

        _modeDual.Content = I18n.T(english, "正反双面", "Dual");
        _modeFront.Content = I18n.T(english, "仅正面", "Front");
        _modeBack.Content = I18n.T(english, "仅背面", "Back");
        _presetHero.Content = I18n.T(english, "默认视角", "Hero");
        _presetEdge.Content = I18n.T(english, "侧看厚度", "Edge");
        _presetFlat.Content = I18n.T(english, "正视", "Flat");
        _syncBtn.Content = I18n.T(english, "同步旋转", "Sync");
        _bgContourBtn.Content = I18n.T(english, "等高线背景", "Contour");
        _bgSolidBtn.Content = I18n.T(english, "纯色", "Solid");
        _bgTransBtn.Content = I18n.T(english, "透明底", "Transparent");
        _bgCustomBtn.Content = I18n.T(english, "自定义背景", "Custom BG");
        _toneLightBtn.Content = I18n.T(english, "亮色", "Light");
        _toneDarkBtn.Content = I18n.T(english, "暗色", "Dark");
        _autoRotBtn.Content = I18n.T(english, "↻ 旋转", "↻ Spin");
        _exportTransBtn.Content = I18n.T(english, "↓ 透明底 PNG", "↓ Trans PNG");
        _exportPromoBtn.Content = I18n.T(english, "↓ 导出 3D 宣传图", "↓ Export 3D Promo");

        foreach (var b in new[] { _presetHero, _presetEdge, _presetFlat, _exportTransBtn })
            UiTheme.StyleButton(b, theme.PanelAlt, theme.Text, theme.Border, fontSize: 11, padding: new Thickness(9, 4));
        UiTheme.StyleButton(_exportPromoBtn, theme.Accent, theme.AccentInk, theme.Accent, fontSize: 11, weight: FontWeight.Bold, padding: new Thickness(11, 4));

        _backendBadge.Background = theme.AccentTint;
        _backendBadge.BorderBrush = theme.AccentTintBorder;
        _backendBadge.BorderThickness = new Thickness(1);
        _backendText.Foreground = theme.Accent;

        _backAngleSlider.IsEnabled = !_syncAngles;
        if (_backAngleBox is not null) _backAngleBox.IsEnabled = !_syncAngles;
        UpdateLabels();
        UpdateActiveStyles();
        UpdateBackendBadge();
        RefreshBackground();
    }

    private void UpdateLabels()
    {
        _thicknessLbl.Text = I18n.T(_english, "厚度mm", "Thick");
        _frontAngleLbl.Text = I18n.T(_english, "正面°", "Front°");
        _backAngleLbl.Text = I18n.T(_english, "背面°", "Back°");
        _backdropLbl.Text = I18n.T(_english, "距mm", "Gap");
        _lightLbl.Text = I18n.T(_english, "光°", "Light°");
        _brightLbl.Text = I18n.T(_english, "亮%", "Bright%");
    }

    private void UpdateActiveStyles()
    {
        StylePill(_modeDual, _layoutMode == AcrylicLayoutMode.Dual);
        StylePill(_modeFront, _layoutMode == AcrylicLayoutMode.Front);
        StylePill(_modeBack, _layoutMode == AcrylicLayoutMode.Back);
        StylePill(_bgContourBtn, _bgMode == AcrylicBgMode.Contour);
        StylePill(_bgSolidBtn, _bgMode == AcrylicBgMode.Solid);
        StylePill(_bgTransBtn, _bgMode == AcrylicBgMode.Transparent);
        StylePill(_bgCustomBtn, _bgMode == AcrylicBgMode.Image);
        StylePill(_toneLightBtn, !_darkTone);
        StylePill(_toneDarkBtn, _darkTone);
        UiTheme.StyleButton(_syncBtn,
            _syncAngles ? _theme.Accent : _theme.PanelAlt,
            _syncAngles ? _theme.AccentInk : _theme.Text,
            _syncAngles ? _theme.Accent : _theme.Border,
            fontSize: 11, weight: _syncAngles ? FontWeight.Bold : FontWeight.SemiBold, padding: new Thickness(9, 4));
        UiTheme.StyleButton(_autoRotBtn,
            _autoRotate ? _theme.Accent : _theme.PanelAlt,
            _autoRotate ? _theme.AccentInk : _theme.Text,
            _autoRotate ? _theme.Accent : _theme.Border,
            fontSize: 11, weight: _autoRotate ? FontWeight.Bold : FontWeight.SemiBold, padding: new Thickness(9, 4));
    }

    private void StylePill(Button b, bool active)
    {
        if (active)
            UiTheme.StyleButton(b, _theme.Accent, _theme.AccentInk, _theme.Accent, fontSize: 11, weight: FontWeight.Bold, padding: new Thickness(8, 3), radius: 5);
        else
            UiTheme.StyleButton(b, Brushes.Transparent, _theme.Muted, Brushes.Transparent, fontSize: 11, weight: FontWeight.SemiBold, padding: new Thickness(8, 3), radius: 5);
    }

    private void UpdateBackendBadge()
    {
        _backendText.Text = _useCpuFallback
            ? I18n.T(_english, "CPU 兜底", "CPU Fallback")
            : I18n.T(_english, "GPU 加速 · 刀线倒角", "GPU · Bevel Cutline");
    }

    public void InvalidateResult(string? message = null)
    {
        Interlocked.Increment(ref _prepRev);
        _source = null;
        _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = false;
        if (!string.IsNullOrWhiteSpace(message))
            _statusInline.Text = message;
    }

    public void SetSource(RenderResult? source, string assetsRoot, string themeHex, bool nameplateHasHole = true, bool resetCamera = false, int mainRevision = 0)
    {
        _source = source;
        _sourceMainRevision = mainRevision;
        _assetsRoot = assetsRoot;
        _themeHex = string.IsNullOrWhiteSpace(themeHex) ? "#dce16a" : themeHex;
        _nameplateHasHole = nameplateHasHole;
        if (source is null)
        {
            _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = false;
            return;
        }

        _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = false;
        int myRev = Interlocked.Increment(ref _prepRev);
        bool templateChanged = !string.Equals(_initializedTemplateId, source.Template.Id, StringComparison.OrdinalIgnoreCase);
        float tMm = (float)source.Template.ThicknessMm;
        if (templateChanged)
        {
            _initializedTemplateId = source.Template.Id;
            _suppressUi = true;
            _thicknessSlider.Value = Math.Clamp(tMm, _thicknessSlider.Minimum, _thicknessSlider.Maximum);
            _frontAngleSlider.Value = 0;
            _backAngleSlider.Value = 0;
            _suppressUi = false;
            UpdateLabels();
        }
        bool shouldResetView = templateChanged || resetCamera;
        float useThick = (float)_thicknessSlider.Value;
        bool hole = _nameplateHasHole;
        _statusInline.Text = "";

        RefreshBackground();

        _ = Task.Run(() =>
        {
            try
            {
                var contour = TemplateContours.ForTemplate(source.Template.Id, (float)source.Template.ArtboardW, (float)source.Template.ArtboardH, hole, useThick, source.Template.ContourId);
                var mesh = ContourMeshBuilder.Build(contour, useThick);
                var sandwich = AcrylicTexturePrep.Prepare(source, 1536, useThick);
                Dispatcher.UIThread.Post(() =>
                {
                    if (myRev != _prepRev) return;
                    _currentMesh = mesh;
                    _currentSandwich = sandwich;
                    _glControl.SetScene(source.Template.Id, mesh, sandwich, useThick);
                    Volatile.Write(ref _readyRev, myRev);
                    _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = !_exporting;
                    if (shouldResetView) SetPreset("hero");
                    PushParams();
                });
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (myRev != _prepRev) return;
                    _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = false;
                    _statusInline.Text = ex.GetBaseException().Message;
                });
            }
        });
    }

    public void UpdateThemeColor(string themeHex)
    {
        _themeHex = string.IsNullOrWhiteSpace(themeHex) ? "#dce16a" : themeHex;
        if (_bgMode == AcrylicBgMode.Contour && !_darkTone)
            RefreshBackground();
    }

    private void RefreshBackground()
    {
        if (_bgMode == AcrylicBgMode.Transparent)
        {
            _bgRev++;
            _viewport.Background = _theme.Checkerboard;
            _bgImage.IsVisible = false;
            return;
        }
        if (_bgMode == AcrylicBgMode.Solid)
        {
            _bgRev++;
            _viewport.Background = Brush.Parse(_solidBgHex);
            _bgImage.IsVisible = false;
            return;
        }
        if (_bgMode == AcrylicBgMode.Image && _customBgBytes is not null)
        {
            _viewport.Background = _theme.StageBg;
            _bgImage.IsVisible = true;
            int myBgRev = ++_bgRev;
            var imgBytes = _customBgBytes;
            _ = Task.Run(() =>
            {
                var buf = AcrylicTexturePrep.RenderImageBackground(imgBytes, 1440, 960);
                Dispatcher.UIThread.Post(() => { if (myBgRev == _bgRev) SetBgBitmap(buf); });
            });
            return;
        }

        // Contour background (recommended tier from real topo-bg.svg)
        _viewport.Background = _darkTone ? Brush.Parse("#606060") : Brush.Parse("#faf9f5");
        _bgImage.IsVisible = true;
        if (string.IsNullOrEmpty(_assetsRoot)) return;
        int myBg = ++_bgRev;
        string root = _assetsRoot;
        string hex = _themeHex;
        bool dark = _darkTone;
        _ = Task.Run(() =>
        {
            var buf = AcrylicTexturePrep.RenderContourBackground(root, hex, dark, 1440, 960);
            Dispatcher.UIThread.Post(() => { if (myBg == _bgRev) SetBgBitmap(buf); });
        });
    }

    private void SetBgBitmap(RgbaBuffer rgba)
    {
        var next = ToWriteableBitmap(rgba);
        var old = _bgBitmap;
        _bgBitmap = next;
        _bgImage.Source = next;
        old?.Dispose();
    }

    private async Task PickCustomBackgroundAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.T(_english, "选择 3D 背景图", "Select 3D Background"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Image") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }]
            });
            string? path = files.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;
            _customBgBytes = await File.ReadAllBytesAsync(path);
            _bgMode = AcrylicBgMode.Image;
            UpdateActiveStyles();
            RefreshBackground();
            PushParams();
        }
        catch (Exception ex)
        {
            _statusInline.Text = ex.GetBaseException().Message;
        }
    }

    private void RenderCpuFallback(int size)
    {
        if (_source is null) return;
        float wMm = (float)(_source.Template.ArtboardW * ContourMeshBuilder.PtToMm);
        float hMm = (float)(_source.Template.ArtboardH * ContourMeshBuilder.PtToMm);
        float tMm = (float)_thicknessSlider.Value;
        float cosP = MathF.Cos(_camPitch);
        var eye = new Vector3(_camDistance * cosP * MathF.Sin(_camYaw), _camDistance * MathF.Sin(_camPitch), _camDistance * cosP * MathF.Cos(_camYaw));
        var layers = new List<MaterialLayer> { new(new RenderedLayer(LayerRole.Preview, "front", _source.Preview, 0, 0), tMm / 2f, 1f) };
        var back = _source.BackPreview ?? _source.Layers.FirstOrDefault(l => l.Role == LayerRole.Back)?.Buffer;
        if (back is not null)
            layers.Add(new(new RenderedLayer(LayerRole.Back, "back", back, 0, 0), -tMm / 2f, 1f));
        var scene = new AcrylicSceneSnapshot(wMm, hMm, tMm, layers, new CameraPreset(eye, Vector3.Zero, Vector3.UnitY, 32f));
        bool backMirrored = _source.BackPreview is null && _source.Layers.Any(l => l.Role == LayerRole.Back);

        _cpuCts?.Cancel();
        _cpuCts?.Dispose();
        var cts = new CancellationTokenSource();
        _cpuCts = cts;
        _ = Task.Run(() =>
        {
            try
            {
                var rgba = _cpuRenderer.Render(scene, size, size, backMirrored, cts.Token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    var next = ToWriteableBitmap(rgba);
                    var old = _cpuBitmap;
                    _cpuBitmap = next;
                    _cpuImage.Source = next;
                    old?.Dispose();
                });
            }
            catch (OperationCanceledException) { }
        }, cts.Token);
    }

    public Func<string, int, bool>? CanCommitExport { get; set; }
    private volatile bool _detached;
    private int _sourceMainRevision;

    private async Task ExportPngAsync(bool transparent)
    {
        if (_exporting || _source is null || _readyRev != Volatile.Read(ref _prepRev)) return;
        string expectedTplId = _source.Template.Id;
        int mainRev = _sourceMainRevision;
        if (!(CanCommitExport?.Invoke(expectedTplId, mainRev) ?? true)) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _exporting = true;
        _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = false;
        int expectedPrepRev = Volatile.Read(ref _prepRev);
        var guard = CanCommitExport;
        bool IsStillValid() => !_detached && expectedPrepRev == Volatile.Read(ref _prepRev)
            && Volatile.Read(ref _readyRev) == expectedPrepRev
            && (guard?.Invoke(expectedTplId, mainRev) ?? true);
        try
        {
            string suffix = transparent ? "3d-transparent" : "3d-promo";
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = transparent
                    ? I18n.T(_english, "导出透明底 3D PNG", "Export Transparent 3D PNG")
                    : I18n.T(_english, "导出 3D 宣传图", "Export 3D Promo PNG"),
                SuggestedFileName = $"{expectedTplId.Replace(':', '_')}-{suffix}",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
                ShowOverwritePrompt = true
            });
            if (file is null) return;
            using var saved = file;
            if (!IsStillValid() || _source is null || !string.Equals(_source.Template.Id, expectedTplId, StringComparison.Ordinal))
            {
                _statusInline.Text = I18n.T(_english, "源图或模板状态已变更，已取消 3D 导出", "Source or template changed; 3D export canceled");
                return;
            }
            _statusInline.Text = I18n.T(_english, "正在渲染 1600×1600 3D PNG…", "Rendering 1600×1600 3D PNG…");

            const int exportSize = 1600;
            bool includeShadow = !transparent && _bgMode != AcrylicBgMode.Transparent;
            RgbaBuffer fg = _glControl.IsHardwareActive
                ? await _glControl.ExportFrameAsync(exportSize, includeShadow)
                : await Task.Run(() => RenderCpuExport(exportSize));

            if (!IsStillValid() || _source is null)
            {
                _statusInline.Text = I18n.T(_english, "源图或模板状态已变更，已取消 3D 导出", "Source or template changed; 3D export canceled");
                return;
            }

            RgbaBuffer finalBuf = transparent || _bgMode == AcrylicBgMode.Transparent
                ? fg
                : await Task.Run(() => CompositeOverBackground(fg, exportSize));

            byte[] encoded = await Task.Run(() =>
            {
                using var ms = new MemoryStream();
                PngExport.Write(ms, finalBuf, 300);
                return ms.ToArray();
            });
            if (!IsStillValid() || _source is null)
            {
                _statusInline.Text = I18n.T(_english, "源图或模板状态已变更，已取消 3D 导出", "Source or template changed; 3D export canceled");
                return;
            }
            string? localPath = saved.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await Task.Run(() => PairedExportWriter.WriteSingleAtomic(localPath, encoded, isPsd: false, preCommitGuard: IsStillValid));
            }
            else
            {
                await using var outStream = await saved.OpenWriteAsync();
                if (!IsStillValid())
                {
                    _statusInline.Text = I18n.T(_english, "源图或模板状态已变更，已取消 3D 导出", "Source or template changed; 3D export canceled");
                    return;
                }
                if (outStream.CanSeek) outStream.SetLength(0);
                await outStream.WriteAsync(encoded);
            }
            if (expectedPrepRev == Volatile.Read(ref _prepRev))
                _statusInline.Text = I18n.T(_english, $"已导出 {saved.Name}", $"Exported {saved.Name}");
        }
        catch (OperationCanceledException)
        {
            _statusInline.Text = I18n.T(_english, "源图或模板状态已变更，已取消 3D 导出", "Source or template changed; 3D export canceled");
        }
        catch (Exception ex)
        {
            _statusInline.Text = I18n.T(_english, $"导出失败：{ex.GetBaseException().Message}", $"Export failed: {ex.GetBaseException().Message}");
        }
        finally
        {
            _exporting = false;
            _exportTransBtn.IsEnabled = _exportPromoBtn.IsEnabled = _source is not null
                && Volatile.Read(ref _readyRev) == Volatile.Read(ref _prepRev)
                && (CanCommitExport?.Invoke(_source.Template.Id, _sourceMainRevision) ?? true);
        }
    }

    private RgbaBuffer RenderCpuExport(int size)
    {
        if (_source is null) throw new InvalidOperationException("No source.");
        float wMm = (float)(_source.Template.ArtboardW * ContourMeshBuilder.PtToMm);
        float hMm = (float)(_source.Template.ArtboardH * ContourMeshBuilder.PtToMm);
        float tMm = (float)_thicknessSlider.Value;
        float cosP = MathF.Cos(_camPitch);
        var eye = new Vector3(_camDistance * cosP * MathF.Sin(_camYaw), _camDistance * MathF.Sin(_camPitch), _camDistance * cosP * MathF.Cos(_camYaw));
        var layers = new List<MaterialLayer> { new(new RenderedLayer(LayerRole.Preview, "front", _source.Preview, 0, 0), tMm / 2f, 1f) };
        var back = _source.BackPreview ?? _source.Layers.FirstOrDefault(l => l.Role == LayerRole.Back)?.Buffer;
        if (back is not null)
            layers.Add(new(new RenderedLayer(LayerRole.Back, "back", back, 0, 0), -tMm / 2f, 1f));
        bool backMirrored = _source.BackPreview is null && _source.Layers.Any(l => l.Role == LayerRole.Back);
        return _cpuRenderer.Render(new AcrylicSceneSnapshot(wMm, hMm, tMm, layers, new CameraPreset(eye, Vector3.Zero, Vector3.UnitY, 32f)), size, size, backMirrored);
    }

    private RgbaBuffer CompositeOverBackground(RgbaBuffer fg, int size)
    {
        RgbaBuffer bg = _bgMode switch
        {
            AcrylicBgMode.Solid => AcrylicTexturePrep.RenderSolidBackground(_solidBgHex, size, size),
            AcrylicBgMode.Image when _customBgBytes is not null => AcrylicTexturePrep.RenderImageBackground(_customBgBytes, size, size),
            _ => AcrylicTexturePrep.RenderContourBackground(_assetsRoot, _themeHex, _darkTone, size, size)
        };
        var outPx = new byte[size * size * 4];
        var bPx = bg.Pixels;
        var fPx = fg.Pixels;
        for (int i = 0; i < outPx.Length; i += 4)
        {
            float fa = fPx[i + 3] / 255f;
            float inv = 1f - fa;
            outPx[i] = (byte)Math.Clamp(fPx[i] * fa + bPx[i] * inv, 0, 255);
            outPx[i + 1] = (byte)Math.Clamp(fPx[i + 1] * fa + bPx[i + 1] * inv, 0, 255);
            outPx[i + 2] = (byte)Math.Clamp(fPx[i + 2] * fa + bPx[i + 2] * inv, 0, 255);
            outPx[i + 3] = 255;
        }
        return new RgbaBuffer(size, size, outPx);
    }

    private static WriteableBitmap ToWriteableBitmap(RgbaBuffer rgba)
    {
        var wb = new WriteableBitmap(new PixelSize(rgba.Width, rgba.Height), new global::Avalonia.Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var lk = wb.Lock();
        int stride = rgba.Width * 4;
        for (int y = 0; y < rgba.Height; y++)
            Marshal.Copy(rgba.Pixels, y * stride, lk.Address + y * lk.RowBytes, stride);
        return wb;
    }
}
