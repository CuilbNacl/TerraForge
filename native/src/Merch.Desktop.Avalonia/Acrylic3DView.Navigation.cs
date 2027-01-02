using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Merch.Core;
using Merch.Viewport3D;

namespace Merch.Desktop.Avalonia;

internal sealed partial class Acrylic3DView
{
    private readonly Border _navigation = new() { HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top, Margin = new(10), Padding = new(7), CornerRadius = UiMetrics.Card, BorderThickness = new(1) };
    private readonly RotateTransform _yawRotation = new();
    private readonly Border _compass = new() { IsVisible = false, IsHitTestVisible = false, Width = 18, Height = 18,
        CornerRadius = new(9), BorderThickness = new(1), Margin = new(0, 0, 6, 0) };
    private readonly TextBlock _readout = new() { FontSize = UiTypography.Small, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _face = new(), _side = new(), _rear = new(), _resetView = new();
    private readonly Button _saveView = new(), _loadView = new(), _proofBtn = new() { IsEnabled = false }, _surface = new();
    private int _viewVersion;
    private CameraBookmark? _bookmark;
    public CameraBookmark? Bookmark
    {
        get => _bookmark;
        set { _bookmark = value; _loadView.IsEnabled = value != null; }
    }
    public event Action? BookmarkChanged;
    public event Action? ProofRequested;
    public bool CanPreview => _source != null && _prepRev == _readyRev;
    public void SetProof(bool enabled)
    {
        _navigation.IsVisible = _toolbar.IsVisible = _hintBorder.IsVisible = !enabled;
        if (enabled) _viewport.Focus();
    }

    private void ConfigureNavigation()
    {
        static StackPanel Row(params Button[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var b in buttons) row.Children.Add(b);
            return row;
        }
        _compass.Child = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M8,1 L12,12 L8,10 L4,12 Z"), Width = 16, Height = 16, RenderTransform = _yawRotation
        };
        _readout.VerticalAlignment = VerticalAlignment.Center;
        var pose = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _compass, _readout } };
        _navigation.Child = new StackPanel { Spacing = 5, Children = {
            Row(_face, _side, _rear, _resetView), pose, Row(_saveView, _loadView, _surface) } };
        _face.Click += (_, _) => Aim(0);
        _side.Click += (_, _) => Aim(MathF.PI / 2);
        _rear.Click += (_, _) => Aim(MathF.PI);
        _resetView.Click += (_, _) => ResetView();
        _proofBtn.Click += (_, _) => ProofRequested?.Invoke();
        _surface.Click += (_, _) => SurfaceMenu();
        _loadView.Click += (_, _) => { if (Bookmark is { } camera) Restore(camera); };
        _saveView.Click += (_, _) =>
        {
            Bookmark = new(_camYaw, _camPitch, _camDistance, _panX, _panY,
                _frontAngleSlider.Value, _backAngleSlider.Value, _syncAngles, (int)_layoutMode);
            BookmarkChanged?.Invoke();
            _statusInline.Text = I18n.T(_english, "视角已记录", "View saved");
        };
    }

    private void Aim(float yaw)
    {
        var flat = AcrylicFraming.Preset(_source?.Template.Id ?? "", _layoutMode, "flat");
        Restore(new(yaw, 0, flat.Distance, 0, 0, 0, 0, _syncAngles, (int)_layoutMode));
    }

    private void ResetView()
    {
        var p = AcrylicFraming.Preset(_source?.Template.Id ?? "", _layoutMode, "hero");
        Restore(new(p.Yaw, p.Pitch, p.Distance, 0, 0, 0, 0, _syncAngles, (int)_layoutMode));
    }

    private void Restore(CameraBookmark v)
    {
        if (!v.IsValid()) return;
        _distanceWheel.Stop();
        _autoTimer.Stop();
        _autoRotate = false;
        _layoutMode = (AcrylicLayoutMode)v.Layout;
        _syncAngles = v.Sync;
        _suppressUi = true;
        try
        {
            _frontAngleSlider.Value = v.Front;
            _backAngleSlider.Value = v.Sync ? v.Front : v.Back;
            _backAngleSlider.IsEnabled = !_syncAngles;
            if (_backAngleBox != null) _backAngleBox.IsEnabled = !_syncAngles;
        }
        finally { _suppressUi = false; }
        (_camYaw, _camPitch, _camDistance, _panX, _panY) = (v.Yaw, v.Pitch, v.Distance, v.PanX, v.PanY);
        UpdateActiveStyles();
        PushParams();
        PushCamera(false);
    }

    private void UpdateReadout()
    {
        var hero = AcrylicFraming.Preset(_source?.Template.Id ?? "", _layoutMode, "hero");
        var yaw = Math.IEEERemainder(_camYaw * 180 / Math.PI, 360);
        if (_compass.IsVisible) _yawRotation.Angle = yaw;
        var gap = _theme.IsIndustrial ? " · " : "   ·   ";
        _readout.Text = $"{(Math.Abs(yaw) < .5 ? 0 : yaw):0}° / {_camPitch * 180 / Math.PI:0}°{gap}{100 * hero.Distance / _camDistance:0}%";
    }

    private void StyleNavigation()
    {
        _statusInline.Text = "";
        _navigation.Background = _theme.Panel;
        _navigation.BorderBrush = _theme.Border;
        _navigation.CornerRadius = _theme.FrameRadius(UiMetrics.Card);
        _navigation.MinWidth = _theme.IsIndustrial ? 166 : 0;
        _compass.IsVisible = _theme.IsIndustrial;
        _compass.BorderBrush = _theme.DropzoneBorder;
        _compass.Background = _theme.InputBg;
        ((global::Avalonia.Controls.Shapes.Path)_compass.Child!).Fill = _theme.Accent;
        _theme.StyleReadout(_readout);
        _readout.Foreground = _theme.IsIndustrial ? _theme.Text : _theme.Muted;
        void Label(Button b, string cn, string en, string tip, string hint)
        {
            b.Content = I18n.T(_english, cn, en);
            ToolTip.SetTip(b, I18n.T(_english, tip, hint));
            _theme.StyleCamera(b);
        }
        Label(_face, "前", "F", "相机正视", "Front camera");
        Label(_side, "侧", "R", "相机右视", "Right camera");
        Label(_rear, "后", "B", "相机后视", "Rear camera");
        Label(_resetView, "复位", "Reset", "恢复默认相机及转角，保留材质", "Reset camera and rotation, keep material");
        Label(_saveView, "记住", "Save", "更新本机保存的一个视角", "Replace the local camera bookmark");
        Label(_loadView, "调用", "Recall", "应用保存的视角和转角", "Restore saved camera and rotation");
        Label(_surface, "场景", "Scene", "背景色和材质参数", "Background and material settings");
        Label(_proofBtn, "全屏", "Full screen", "F11 全屏 · Esc 或双击退出", "F11 full screen · Esc or double-click to exit");
        ToolTip.SetTip(_readout, I18n.T(_english, "水平角 / 俯仰角 · 相对默认缩放", "Yaw / pitch · Zoom relative to default"));
        UpdateReadout();
    }

    private void SurfaceMenu()
    {
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var panel = new StackPanel { Spacing = 8 };
        if (_theme.IsIndustrial) panel.Children.Add(_theme.PopupHeading(new TextBlock
            { Text = I18n.T(_english, "场景与材质", "Scene & material") }, "3D"));
        panel.Children.Add(colors);
        var fly = new Flyout { Content = panel };
        foreach (var hex in new[] { "#ffffff", "#f1f5f9", "#adb7c2", "#282828", "#111318", "#000000" })
        {
            var tile = new Button { Width = 26, Height = 26, Padding = new(0), Background = Brush.Parse(hex), BorderBrush = _theme.Border, BorderThickness = new(1) };
            ToolTip.SetTip(tile, hex);
            global::Avalonia.Automation.AutomationProperties.SetName(tile, hex);
            tile.Click += (_, _) => { _solidBgHex = hex; _bgMode = AcrylicBgMode.Solid;
                UpdateActiveStyles(); RefreshBackground(); PushParams(); fly.Hide(); };
            colors.Children.Add(tile);
        }
        var sizes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var n in new[] { 2, 3, 4, 5 })
        {
            var b = new Button { Content = $"{n} mm", Padding = new(6, 4) };
            if (_theme.IsIndustrial) _theme.StyleBrowserFilter(b, Math.Abs(_thicknessSlider.Value - n) < .001);
            b.Click += (_, _) => { _thicknessSlider.Value = n; fly.Hide(); };
            sizes.Children.Add(b);
        }
        panel.Children.Add(sizes);
        var reset = new Button { Content = I18n.T(_english, "还原模板厚度与灯光", "Reset thickness and lighting"), HorizontalAlignment = HorizontalAlignment.Stretch };
        if (_theme.IsIndustrial) _theme.StyleViewportTool(reset);
        reset.Click += (_, _) => { _thicknessSlider.Value = Math.Clamp(_source?.Template.ThicknessMm ?? 4, 1, 10);
            _lightSlider.Value = 135; _brightSlider.Value = 30; _backdropSlider.Value = 8; fly.Hide(); };
        panel.Children.Add(reset);
        fly.ShowMenuAt(_surface);
    }
}
