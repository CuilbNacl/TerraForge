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
    private WorkspacePreferences _layout = new();
    private readonly Button _workspaceMenu = new() { Focusable = false };
    private readonly Border _gripLine = new() { Width = 2, Height = 46, CornerRadius = new(1) };
    private readonly Border _splitter = new()
    {
        Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right,
        Width = 8, Cursor = new Cursor(StandardCursorType.SizeWestEast), Focusable = true
    };
    private IPointer? _sizingPointer;
    private double _startWidth, _startPointerX, _savedWidth;
    private bool _focusMode;
    private readonly TextBlock _position = new() { FontSize = UiTypography.Small, VerticalAlignment = VerticalAlignment.Center };
    private readonly WheelScrollViewer _sidebarScroll = new()
    {
        Margin = new Thickness(0, 0, 8, 0),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private enum Group { Media, Colors, Text, Advanced }
    private readonly Dictionary<Group, (Button Button, TextBlock Arrow, Control Body)> _groups = [];

    private void UpdateSidebar()
    {
        _sidebarScroll.Scroll.Stop();
        bool studio = _activeTab == PreviewTab.Cutout;
        bool visible = _layout.Visible(Bounds.Width, studio, _focusMode);
        _toggleSidebar.Content = _focusMode ? PT("退出专注", "Exit focus") :
            visible ? PT("收起左栏", "Hide panel") : PT("展开左栏", "Show panel");
        _workspaceMenu.Content = PT("工作区 ▾", "Workspace ▾");
        ToolTip.SetTip(_splitter, PT("拖动调整宽度，双击还原。方向键微调。", "Drag to resize, double-click to reset. Arrow keys fine-tune."));
        _sidebarPanel.IsVisible = _splitter.IsVisible = visible;
        var column = ((Grid)_sidebarPanel.Parent!).ColumnDefinitions[0];
        var width = new GridLength(visible ? _layout.WidthFor(Bounds.Width) : 0);
        if (column.Width != width) column.Width = width;
        SizeBrand();
        _position.Text = "";
    }

    private void ConfigureSidebar(Grid workspace)
    {
        _splitter.Child = _gripLine;
        workspace.Children.Add(_splitter);
        _toggleSidebar.Click += (_, _) =>
        {
            if (_focusMode) { SetFocusMode(false); return; }
            _layout = _layout.WithVisibility(_activeTab == PreviewTab.Cutout, !_sidebarPanel.IsVisible);
            UpdateSidebar();
            QueuePreferences();
        };
        _workspaceMenu.Click += (_, _) => ShowWorkspaceMenu();
        _advancedExpander.PropertyChanged += (_, e) =>
        {
            if (e.Property != Expander.IsExpandedProperty) return;
            _layout = _layout with { Advanced = _advancedExpander.IsExpanded };
            QueuePreferences();
        };
        _splitter.PointerEntered += (_, _) => _gripLine.Background = _theme.Accent;
        _splitter.PointerExited += (_, _) => { if (_sizingPointer == null) _gripLine.Background = _theme.Muted; };
        _splitter.PointerPressed += (_, e) =>
        {
            if (_sizingPointer != null || !e.GetCurrentPoint(_splitter).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _splitter.Focus();
            if (e.ClickCount == 2) { SetSidebarWidth(WorkspacePreferences.DefaultWidth); return; }
            _savedWidth = _layout.Width;
            _startWidth = _sidebarPanel.Bounds.Width;
            _startPointerX = e.GetPosition(this).X;
            _sizingPointer = e.Pointer;
            e.Pointer.Capture(_splitter);
        };
        _splitter.PointerMoved += (_, e) =>
        {
            if (_sizingPointer != e.Pointer) return;
            var width = Math.Round(_startWidth + e.GetPosition(this).X - _startPointerX);
            SetSidebarWidth((_layout with { Width = width }).WidthFor(Bounds.Width));
            e.Handled = true;
        };
        _splitter.PointerReleased += (_, e) =>
        {
            if (_sizingPointer != e.Pointer) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        _splitter.PointerCaptureLost += (_, _) =>
        {
            _sizingPointer = null;
            _gripLine.Background = _splitter.IsPointerOver ? _theme.Accent : _theme.Muted;
            QueuePreferences();
        };
        _splitter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _sizingPointer != null)
            {
                SetSidebarWidth(_savedWidth);
                _sizingPointer.Capture(null);
            }
            else if (e.Key is Key.Left or Key.Right)
            {
                int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
                double width = _layout.WidthFor(Bounds.Width) + (e.Key == Key.Left ? -step : step);
                SetSidebarWidth((_layout with { Width = width }).WidthFor(Bounds.Width));
            }
            else return;
            e.Handled = true;
        };
        SizeChanged += (_, _) => UpdateSidebar();
    }

    private void SetSidebarWidth(double width)
    {
        if (_layout.Width == width) return;
        _layout = _layout with { Width = width };
        UpdateSidebar();
        if (_sizingPointer == null) QueuePreferences();
    }

    private readonly Dictionary<Group, Border> _groupIndices = [];

    private Button GroupButton(Group group, TextBlock title, Control body)
    {
        var arrow = new TextBlock { Width = 14, VerticalAlignment = VerticalAlignment.Center, FontSize = UiTypography.Emphasis };
        var index = new Border
        {
            IsVisible = false, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(5, 1),
            VerticalAlignment = VerticalAlignment.Center, CornerRadius = new(1), BorderThickness = new(2, 0, 0, 0),
            Child = new TextBlock { Text = $"{(int)group + 1:00}", FontWeight = FontWeight.Bold, FontSize = UiTypography.Small }
        };
        _groupIndices.Add(group, index);
        var header = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, index, title } }
        };
        _groups.Add(group, (header, arrow, body));
        header.Click += (_, _) =>
        {
            _layout = group switch
            {
                Group.Media => _layout with { Media = !_layout.Media },
                Group.Colors => _layout with { Colors = !_layout.Colors },
                _ => _layout with { Text = !_layout.Text }
            };
            RefreshGroups();
            QueuePreferences();
        };
        return header;
    }

    private void RefreshGroups()
    {
        foreach (var (group, (button, arrow, body)) in _groups)
        {
            bool expanded = group switch { Group.Media => _layout.Media, Group.Colors => _layout.Colors, _ => _layout.Text };
            body.IsVisible = expanded;
            arrow.Text = expanded ? "▾" : "▸";
            arrow.Foreground = _theme.Muted;
            var index = _groupIndices[group];
            index.IsVisible = _theme.IsIndustrial;
            index.Background = expanded ? _theme.Signal : _theme.PanelAlt;
            index.BorderBrush = _theme.Text;
            ((TextBlock)index.Child!).Foreground = expanded ? _theme.AccentInk : _theme.Text;
            _theme.StyleGroup(button);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(button, expanded ? PT("收起分组", "Collapse section") : PT("展开分组", "Expand section"));
        }
    }

    private void ResetWorkspace()
    {
        _layout = new();
        _overlay.PrintLines = PrintLines.None;
        _canvasPrefs = new();
        ApplyCanvasView();
        if (_face != CanvasFace.Both) SetFace(CanvasFace.Both);
        _advancedExpander.IsExpanded = _layout.Advanced;
        _sidebarScroll.Scroll.Stop();
        _sidebarScroll.Offset = default;
        RefreshGroups();
        SetFocusMode(false);
        UpdateSidebar();
        QueuePreferences();
    }

    private void ShowWorkspaceMenu()
    {
        var panel = new StackPanel { Spacing = 3, MinWidth = 216 };
        var menu = new Flyout { Content = panel };
        if (_theme.IsIndustrial) panel.Children.Add(_theme.PopupHeading(new TextBlock { Text = PT("工作区", "Workspace") }, "UI"));
        void Item(string name, string key, Action action)
        {
            var label = new TextBlock { Text = name };
            var hint = new TextBlock { Text = key, Foreground = _theme.Muted };
            if (_theme.IsIndustrial) hint.FontFamily = UiTypography.ColorValue;
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16 };
            Grid.SetColumn(hint, 1);
            row.Children.Add(label);
            row.Children.Add(hint);
            var b = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            b.Click += (_, _) => { menu.Hide(); action(); };
            panel.Children.Add(b);
        }
        Item(_focusMode ? PT("退出专注", "Exit focus") : PT("专注模式", "Focus mode"), "Tab", () => SetFocusMode(!_focusMode));
        if (_activeTab == PreviewTab.Cards)
            Item(PT("纯成品预览", "Clean preview"), "F11", ToggleProof);
        panel.Children.Add(new Separator());
        if (_activeTab is PreviewTab.Promo or PreviewTab.Acrylic3D)
            Item(PT("全屏成品预览", "Full screen"), "F11", ToggleProductPreview);
        Item(PT("外观", "Appearance"), _theme.IsIndustrial ? PT("终末地", "Endfield") : PT("经典", "Classic"),
            () => Dispatcher.UIThread.Post(() => ShowAppearanceMenu(_workspaceMenu)));
        Item(PT("恢复默认布局", "Reset workspace"), "", ResetWorkspace);
        menu.ShowMenuAt(_workspaceMenu);
    }

    private bool LayoutBusy => _scrubbing != null || _navigator.Dragging || _sizingPointer != null || _stagePointer != null || _draggingSlider != null ||
        _loadingProject || _activeCutoutView is { CanSnapshot: false };

    private void SetFocusMode(bool enabled)
    {
        if (enabled == _focusMode || (enabled && LayoutBusy)) return;
        _focusMode = enabled;
        _topbar.IsVisible = _statusBar.IsVisible = !enabled;
        _activeCutoutView?.SetInspectorVisible(!enabled);
        UpdateSidebar();
        if (_activeTab == PreviewTab.Cards) _stageOuter.Focus();
        else if (_activeTab == PreviewTab.Cutout) _activeCutoutView?.FocusCanvas();
    }

    private bool _productPreview, _previousFocus;
    private WindowState _previousWindowState;

    private void ToggleProductPreview()
    {
        if (!_productPreview)
        {
            if (LayoutBusy || _activeTab is not (PreviewTab.Promo or PreviewTab.Acrylic3D)) return;
            if (_activeTab == PreviewTab.Promo ? !_promoView.IsRenderedForCurrentSettings : !_acrylic3DView.CanPreview) return;
            if (_fullQualityRevision != _revision || _exportGuard.State != PreviewSessionState.Ready) return;
            _previousWindowState = WindowState;
            _previousFocus = _focusMode;
            SetFocusMode(true);
            _tabsBar.IsVisible = false;
            _productPreview = true;
            if (_activeTab == PreviewTab.Promo) _promoView.SetProof(true);
            else _acrylic3DView.SetProof(true);
            WindowState = WindowState.FullScreen;
        }
        else
        {
            _productPreview = false;
            WindowState = _previousWindowState;
            _tabsBar.IsVisible = true;
            _promoView.SetProof(false);
            _acrylic3DView.SetProof(false);
            SetFocusMode(_previousFocus);
        }
    }

    private bool HandleWorkspaceKey(KeyEventArgs e, IInputElement? focused)
    {
        if (_productPreview)
        {
            if (e.Key is Key.F11 or Key.Escape) ToggleProductPreview();
            return e.KeyModifiers != KeyModifiers.Alt;
        }
        if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.None && _activeTab is PreviewTab.Promo or PreviewTab.Acrylic3D)
        {
            ToggleProductPreview();
            return true;
        }
        if (_proof.IsVisible)
        {
            if (e.Key is Key.F11 or Key.Escape) ToggleProof();
            return e.KeyModifiers != KeyModifiers.Alt;
        }
        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (e.Key == Key.F11 && _activeTab == PreviewTab.Cards)
        {
            ToggleProof();
            return true;
        }
        // Keep normal Tab navigation in the property panel, menus and text inputs.
        bool canvas = focused == _stageOuter || _activeCutoutView?.CanvasFocused == true ||
            (focused == null && _activeTab is PreviewTab.Cards or PreviewTab.Cutout);
        if (e.Key == Key.Tab && canvas && !LayoutBusy)
        {
            SetFocusMode(!_focusMode);
            return true;
        }
        if (e.Key == Key.Escape && _focusMode && !LayoutBusy && !IsCutoutInputFocused(focused) &&
            _activeCutoutView is not { NeedsEscape: true })
        {
            SetFocusMode(false);
            return true;
        }
        return false;
    }

    // Display the accepted render in a separate, read-only layer. Never change selection,
    // zoom, snapping, guides, or the underlying editor's undo and dirty state.
    private readonly Grid _proof = new() { IsVisible = false, Focusable = true, FocusAdorner = null };
    private readonly Image _proofFront = new() { Stretch = Stretch.Uniform };
    private readonly Image _proofBack = new() { Stretch = Stretch.Uniform };

    private void ConfigureProof(Grid shell)
    {
        Grid.SetRowSpan(_proof, 3);
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        pair.Children.Add(_proofFront);
        pair.Children.Add(_proofBack);
        _proof.Children.Add(pair);
        _proof.SizeChanged += (_, _) => SizeProof();
        _proof.PointerPressed += (_, e) => { e.Handled = true; ToggleProof(); };
        shell.Children.Add(_proof);
    }

    private void SizeProof()
    {
        if (_proofFront.Source is not { } front) return;
        var back = _proofBack.Source;
        double w = _proof.Bounds.Width - 48 - (back == null ? 0 : 24);
        double h = _proof.Bounds.Height - 48;
        if (w <= 0 || h <= 0) return;
        double scale = Math.Min(w / (front.Size.Width + (back?.Size.Width ?? 0)), h / Math.Max(front.Size.Height, back?.Size.Height ?? 0));
        foreach (var image in new[] { _proofFront, _proofBack })
        {
            if (image.Source is not { } source) continue;
            image.Width = source.Size.Width * scale;
            image.Height = source.Size.Height * scale;
        }
    }

    private void ToggleProof()
    {
        if (_proof.IsVisible)
        {
            _proof.IsVisible = false;
            _proofFront.Source = _proofBack.Source = null;
            _stageOuter.Focus();
            return;
        }
        if (_activeTab != PreviewTab.Cards || LayoutBusy) return;
        _stageOuter.Focus();
        if (_busy || _bitmap == null || _previewErrorBanner.IsVisible || _renderedRevision != _revision || _result?.Diagnostic != null)
        {
            SetStatus(en => I18n.T(en, "请在当前画面渲染成功后再预览。", "Wait for a successful render before previewing."));
            return;
        }
        _proofFront.Source = _face == CanvasFace.Back ? _backBitmap : _bitmap;
        _proofBack.Source = _face == CanvasFace.Both ? _backBitmap : null;
        _proofBack.IsVisible = _proofBack.Source != null;
        _proof.IsVisible = true;
        SizeProof();
        _proof.Focus();
    }

    private void ReportPosition(Point p)
    {
        if (_focusMode) return;
        bool back = _overlay.HasBackCard && _overlay.BackCardRect.Contains(p);
        if (!back && !_overlay.FrontCardRect.Contains(p)) { _position.Text = ""; return; }
        var doc = _overlay.ViewToDoc(p, back);
        _position.Text = (back ? PT("背面", "Back") : PT("正面", "Front")) +
            $"   X {Math.Floor(doc.X)}   Y {Math.Floor(doc.Y)} px";
    }

    private readonly Button _previousTemplates = new() { Content = "‹", Focusable = false };
    private readonly Button _nextTemplates = new() { Content = "›", Focusable = false };
    private readonly WheelScrollViewer _templateScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    private Control BuildTemplateStrip()
    {
        var strip = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto") };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _allTemplates, _importAkmtPillBtn, _removeAkmtBtn }
        };
        Grid.SetColumn(actions, 3);
        strip.Children.Add(actions);
        _templateScroll.Content = _templatePillsPanel;
        Grid.SetColumn(_templateScroll, 1);
        Grid.SetColumn(_nextTemplates, 2);
        strip.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _templateIndex, _previousTemplates } });
        strip.Children.Add(_templateScroll);
        strip.Children.Add(_nextTemplates);
        _templateScroll.Scroll.HorizontalStrip = true;
        _previousTemplates.Click += (_, _) => _templateScroll.Scroll.By(new Vector(-_templateScroll.Viewport.Width * .7, 0));
        _nextTemplates.Click += (_, _) => _templateScroll.Scroll.By(new Vector(_templateScroll.Viewport.Width * .7, 0));
        void RefreshStrip()
        {
            // Measure against the available space without the arrow buttons to avoid a layout loop.
            bool overflow = _templateScroll.Extent.Width + actions.Bounds.Width + (_templateIndex.IsVisible ? _templateIndex.DesiredSize.Width : 0) > strip.Bounds.Width + 1;
            _previousTemplates.IsVisible = _nextTemplates.IsVisible = overflow;
            _previousTemplates.IsEnabled = _templateScroll.Offset.X > 1;
            _nextTemplates.IsEnabled = _templateScroll.Offset.X + _templateScroll.Viewport.Width < _templateScroll.Extent.Width - 1;
        }
        strip.SizeChanged += (_, _) => { RefreshStrip(); RevealTemplate(); };
        actions.SizeChanged += (_, _) => { RefreshStrip(); RevealTemplate(); };
        _templateScroll.ScrollChanged += (_, _) => RefreshStrip();
        return strip;
    }

    private int _revealVersion;
    private void RevealTemplate(bool animate = false)
    {
        _templateScroll.Scroll.Stop();
        int version = ++_revealVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || version != _revealVersion || !_nextTemplates.IsVisible) return;
            var button = _templatePills.FirstOrDefault(t => t.Def.Id == _selectedTemplate?.Id).Btn;
            if (button?.TranslatePoint(default, _templatePillsPanel) is not { } p) return;
            double left = p.X - _templateScroll.Offset.X;
            double right = left + button.Bounds.Width - _templateScroll.Viewport.Width;
            double distance = left < 0 ? left : Math.Max(0, right);
            _templateScroll.Scroll.By(new Vector(distance, 0), direct: !animate);
        }, DispatcherPriority.Loaded);
    }

    private void UpdateCanvasHints()
    {
        double width = _tabsBar.Child!.Bounds.Width;
        _stageHint.IsVisible = width >= (_english ? 1180 : 1040);
        _frontCardTag.IsVisible = width >= (_english ? 1000 : 820);
        _canvasTools.HorizontalAlignment = width < (_english ? 800 : 740)
            ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void ApplyWorkspaceTheme()
    {
        RefreshGroups();
        _proof.Background = _theme.StageBg;
        _position.Foreground = _theme.Muted;
        _gripLine.Background = _theme.Muted;
        foreach (var b in new[] { _previousTemplates, _nextTemplates })
            _theme.StyleTemplateArrow(b);
    }
}

internal sealed partial class CutoutStudioView
{
    private Grid _studioBody = null!;
    private Border _studioInspector = null!;
    private bool _inspectorVisible = true;
    internal bool CanvasFocused => _canvas.IsFocused;
    internal bool NeedsEscape => _canvas.Inspecting || _canvas.HasDraft || _canvas.IsTransforming || _canvas.IsCropping || _canvas.EditingGesture;
    internal void FocusCanvas() => _canvas.Focus();
    internal void SetInspectorVisible(bool visible)
    {
        _inspectorVisible = visible;
        _studioInspector.IsVisible = visible;
        _studioBody.ColumnDefinitions[1].Width = new GridLength(visible ? 296 : 0);
        _studioBody.ColumnSpacing = visible ? 8 : 0;
    }
}
