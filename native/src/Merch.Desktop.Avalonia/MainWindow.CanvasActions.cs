using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private enum PlacementAction { CenterX, CenterY, Fit, Fill, FlipX, FlipY, Reset, Copy, Paste }
    private sealed record PlacementCopy(StageSelection Kind, double Scale, float X, float Y, double Angle,
        float ScaleX, float ScaleY, bool FlipX, bool FlipY);
    private PlacementCopy? _copiedPlacement;
    private readonly Button _quickFit = new(), _quickFill = new(), _quickMore = new();

    private void BuildQuickTools()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        Button Add(string label, Action action, WorkbenchIcon? icon = null)
        {
            var b = new Button { Content = label };
            if (icon is { } glyph) _theme.CommandLabel(b, label, glyph);
            b.Click += (_, _) => action();
            row.Children.Add(b);
            return b;
        }
        Add(PT("水平居中","Center X"), () => PlaceSelection(PlacementAction.CenterX), WorkbenchIcon.CenterX);
        Add(PT("垂直居中","Center Y"), () => PlaceSelection(PlacementAction.CenterY), WorkbenchIcon.CenterY);
        _theme.CommandLabel(_quickFit, PT("完整显示","Fit"), WorkbenchIcon.Fit);
        _theme.CommandLabel(_quickFill, PT("铺满画幅","Fill"), WorkbenchIcon.Fill);
        _quickMore.Content = PT("更多 ▾","More ▾");
        if (_quickBar.Child is StackPanel previous) previous.Children.Clear();
        else
        {
            _quickFit.Click += (_, _) => PlaceSelection(PlacementAction.Fit);
            _quickFill.Click += (_, _) => PlaceSelection(PlacementAction.Fill);
            _quickMore.Click += (_, _) => ShowSelectionMenu(_quickMore);
        }
        row.Children.Add(_quickFit);
        row.Children.Add(_quickFill);
        row.Children.Add(_quickMore);
        var close = Add("×", () => SetCanvasPreferences(_canvasPrefs with { QuickTools = false }));
        ToolTip.SetTip(close, PT("关闭快捷栏，可在画布视图中恢复","Hide toolbar. Restore in View."));
        foreach (var button in row.Children.OfType<Button>())
        {
            button.Focusable = false;
            _theme.StyleQuickAction(button);
        }
        _quickBar.Child = row;
        UpdateQuickTools();
    }

    private void UpdateQuickTools()
    {
        _quickBar.IsVisible = _canvasPrefs.QuickTools && _overlay.ShowTransformBox && _stagePointer == null &&
            _stageSelection != StageSelection.None && FaceVisible(SelectedBack);
        _quickFit.IsVisible = _quickFill.IsVisible = _stageSelection != StageSelection.Logo;
        if (!_quickBar.IsVisible && !_navigatorHost.IsVisible) return;
        if (_stagePointer != null || _navigator.Dragging || _cardsHost.Bounds.Width < 1) return;
        // Float in the label margin. Keep the eight resize handles and rotation knob accessible.
        var size = _cardsHost.Bounds.Size;
        var handles = Array.Empty<Point>();
        if (_overlay.ShowTransformBox && _overlay.TransformCardRect.Width > 0)
        {
            var box = _overlay.GetBoxPoints();
            handles = box.Corners.Concat(box.Midpoints).Append(box.RotateKnob).ToArray();
        }
        bool Free(Rect r) => !handles.Any(r.Inflate(11).Contains);
        Rect nav = default;
        if (_navigatorHost.IsVisible)
        {
            double w = _navigator.Width + 2, h = _navigator.Height + 2;
            // Slide along the edge first. Jumping between corners can cover the opposite handle.
            Rect? FindSpace(double left)
            {
                double y = size.Height - h - 10;
                foreach (var p in handles.OrderByDescending(p => p.Y))
                {
                    if (new Rect(left, y, w, h).Inflate(12).Contains(p))
                        y = Math.Floor(p.Y - h - 13);
                }
                return y >= 10 ? new Rect(left, y, w, h) : null;
            }
            nav = FindSpace(size.Width - w - 10) ?? FindSpace(10) ??
                FindSpace((size.Width - w) / 2) ?? new Rect(size.Width - w - 10, size.Height - h - 10, w, h);
            _navigatorHost.HorizontalAlignment = HorizontalAlignment.Left;
            _navigatorHost.VerticalAlignment = VerticalAlignment.Top;
            _navigatorHost.Margin = new Thickness(nav.X, nav.Y, 0, 0);
        }
        if (!_quickBar.IsVisible) return;
        _quickBar.Measure(Size.Infinity);
        double width = _quickBar.DesiredSize.Width, height = _quickBar.DesiredSize.Height;
        foreach (var y in new[] { VerticalAlignment.Top, VerticalAlignment.Bottom })
        foreach (var x in new[] { HorizontalAlignment.Center, HorizontalAlignment.Left, HorizontalAlignment.Right })
        {
            double left = x == HorizontalAlignment.Left ? 0 : x == HorizontalAlignment.Center ? (size.Width - width) / 2 : size.Width - width;
            var region = new Rect(left, y == VerticalAlignment.Top ? 0 : size.Height - height, width, height);
            if (!Free(region) || nav.Intersects(region)) continue;
            _quickBar.HorizontalAlignment = x;
            _quickBar.VerticalAlignment = y;
            return;
        }
    }

    private void ShowSelectionMenu(Control owner)
    {
        if (LayoutBusy || _proof.IsVisible) return;
        var menu = new ContextMenu();
        var template = _selectedTemplate;
        var selection = _stageSelection;
        void Item(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) =>
            {
                if (template == _selectedTemplate && selection == _stageSelection &&
                    _activeTab == PreviewTab.Cards && !LayoutBusy && !_proof.IsVisible) action();
            };
            menu.Items.Add(item);
        }
        void Command(string zh, string en, PlacementAction action, bool enabled = true) =>
            Item(PT(zh, en), () => PlaceSelection(action), enabled);
        void Sep() => menu.Items.Add(new Separator());
        bool front = selection == StageSelection.FrontPortrait;
        if (front || selection == StageSelection.None && _frontFrame.IsVisible)
        {
            Item(HasActivePortrait ? PT("更换立绘","Replace portrait") : PT("导入立绘","Import portrait"), () => _ = PickPortraitOrPsdAsync());
            if (HasActivePortrait && SupportsPenCutout(template))
                Item(PT("进入抠图工作台","Cutout Studio"), () => _ = SwitchTabAsync(PreviewTab.Cutout));
            Sep();
        }
        if (selection == StageSelection.BackPortrait || selection == StageSelection.None && _backFrame.IsVisible && SupportsBackImage(template?.Id))
            Item(PT("选择背面图","Choose back image"), () => _importBackImgBtn.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
        if (selection != StageSelection.None)
        {
            Command("水平居中","Center horizontally", PlacementAction.CenterX);
            Command("垂直居中","Center vertically", PlacementAction.CenterY);
            if (selection != StageSelection.Logo)
            {
                Command("完整显示","Fit image", PlacementAction.Fit);
                Command("铺满画幅","Fill frame", PlacementAction.Fill);
            }
            Sep();
            if (front)
            {
                Command("水平翻转","Flip horizontally", PlacementAction.FlipX);
                Command("垂直翻转","Flip vertically", PlacementAction.FlipY);
            }
            Command("重置构图","Reset placement", PlacementAction.Reset);
            Sep();
            Command("复制构图参数","Copy placement", PlacementAction.Copy);
            Command("粘贴构图参数","Paste placement", PlacementAction.Paste, _copiedPlacement?.Kind == selection);
            Sep();
        }
        if (CanPair && _face != CanvasFace.Both) Item(PT("显示正反面","Show both"), () => SetFace(CanvasFace.Both));
        Item(PT("适应窗口","Fit view"), ResetStageCamera);
        Item(PT("画布视图…","View…"), () => ShowCanvasView(_viewButton));
        if (owner == _quickMore) menu.Placement = global::Avalonia.Controls.PlacementMode.Top;
        menu.Open(owner);
    }

    private void PlaceSelection(PlacementAction action)
    {
        if (LayoutBusy || _proof.IsVisible || _activeTab != PreviewTab.Cards || _selectedTemplate is not { } t ||
            !FaceVisible(SelectedBack) || GetStageBounds(t) is not { } current) return;
        _stageOuter.Focus();
        bool front = _stageSelection == StageSelection.FrontPortrait;
        var (x, y, scale) = StageFields();
        var box = current.Bounds;
        if (action == PlacementAction.Copy)
        {
            _copiedPlacement = new(_stageSelection, scale.Value, StageOffset(x), StageOffset(y), current.Rotation,
                _portraitScaleX, _portraitScaleY, _portraitFlipH, _portraitFlipV);
            SetStatus(en => I18n.T(en, "已复制构图，可粘贴到同类对象。", "Placement copied for the same object type."));
            return;
        }
        if (action == PlacementAction.Paste && _copiedPlacement?.Kind != _stageSelection) return;
        RecordComposition();
        var before = CaptureComposition();
        bool limited = false;
        _suppressSchedule = true;
        try
        {
            if (action is PlacementAction.Reset or PlacementAction.Paste)
            {
                var p = action == PlacementAction.Paste ? _copiedPlacement : null;
                double desired = p?.Scale ?? 1;
                scale.Value = Math.Clamp(desired, scale.Minimum, scale.Maximum);
                limited = desired != scale.Value;
                x.Text = StageNumber(p?.X ?? 0);
                y.Text = StageNumber(p?.Y ?? 0);
                if (front)
                {
                    _portraitScaleX = p?.ScaleX ?? 1;
                    _portraitScaleY = p?.ScaleY ?? 1;
                    _portraitRotSlider.Value = p?.Angle ?? 0;
                    _portraitFlipH = p?.FlipX ?? false;
                    _portraitFlipV = p?.FlipY ?? false;
                }
                else if (box.SupportsRotation) _logoRot.Text = StageNumber(p?.Angle ?? 0);
            }
            else if (action == PlacementAction.FlipX && front) _portraitFlipH = !_portraitFlipH;
            else if (action == PlacementAction.FlipY && front) _portraitFlipV = !_portraitFlipV;
            else
            {
                CanvasPlacement Visible(StageTransformBounds b) => CanvasPlacement.Visible(b, current.Rotation,
                    front ? _portraitCrop : null, _portraitFlipH, _portraitFlipV);
                double cx = t.Width / 2d, cy = t.Height / 2d;
                if (action is PlacementAction.Fit or PlacementAction.Fill)
                {
                    // Respect a template's dedicated portrait window, including clipped artwork slots.
                    var frame = front ? GetFrontPlacement(t).PortraitBox : Merch.Rendering.StageElementPlacement.BackFrame(t);
                    double width = t.Width, height = t.Height;
                    if (frame is { Width: > 0, Height: > 0 } r)
                    {
                        cx = r.MidX; cy = r.MidY;
                        width = r.Width; height = r.Height;
                    }
                    double desired = scale.Value * Visible(box).FitFactor(width, height, action == PlacementAction.Fill);
                    scale.Value = Math.Clamp(desired, scale.Minimum, scale.Maximum);
                    limited = Math.Abs(scale.Value - desired) > .0001;
                    // Bottom-anchored artwork moves its center as the scale changes.
                    box = GetStageBounds(t)!.Value.Bounds;
                }
                var offsets = Visible(box).CenteredOffsets(box, StageOffset(x), StageOffset(y), cx, cy);
                if (action != PlacementAction.CenterY) x.Text = StageNumber(offsets.X);
                if (action != PlacementAction.CenterX) y.Text = StageNumber(offsets.Y);
            }
        }
        finally { _suppressSchedule = false; }
        if (before != CaptureComposition())
        {
            UpdateFlipButtonsStyle();
            UpdatePortraitLabels();
            if (_stageSelection == StageSelection.Logo) QueuePreferences();
            SyncOverlay();
            ScheduleImmediate();
        }
        if (limited) SetStatus(en => I18n.T(en, "已达到当前素材缩放限制。", "Image scale limit reached."));
    }
}
