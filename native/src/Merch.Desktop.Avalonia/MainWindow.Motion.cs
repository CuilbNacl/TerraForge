using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly UiMotion _tabMotion = new();
    private readonly UiMotion _toolMotion = new();
    private readonly Border _tabLine = new()
    {
        Width = 1, Height = 1, UseLayoutRounding = false, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top, RenderTransformOrigin = RelativePoint.TopLeft,
        IsHitTestVisible = false, Opacity = 0
    };
    private Rect _movingLine;
    private int? _studioEntrance;

    private Button TabButton(PreviewTab tab) => tab switch
    {
        PreviewTab.Promo => _tabPromoBtn,
        PreviewTab.Acrylic3D => _tab3dBtn,
        PreviewTab.Layers => _tabLayersBtn,
        PreviewTab.Cutout => _tabCutoutBtn,
        _ => _tabCardsBtn
    };

    private Rect TabBand(Button button)
    {
        if (_tabLine.Parent is not Control host || button.TranslatePoint(default, host) is not { } p) return default;
        var size = button.Bounds.Size;
        double height = size.Height * UiTheme.SelectionBandFraction;
        return new Rect(p.X, p.Y + size.Height - height, size.Width, height);
    }

    private void StopTabMotion()
    {
        _studioEntrance = null;
        _toolMotion.Stop();
        _tabMotion.Stop();
    }

    private void EnterTab(Rect from, PreviewTab tab)
    {
        // The editor and GL surface stay at their final opacity and input coordinates.
        switch (tab)
        {
            case PreviewTab.Cards: _toolMotion.Enter(_canvasTools, _canvasTools); break;
            case PreviewTab.Promo: _toolMotion.Enter(_promoView.Toolbar, _promoView); break;
            case PreviewTab.Acrylic3D: _toolMotion.Enter(_acrylic3DView.Toolbar, _acrylic3DView); break;
            case PreviewTab.Layers: _toolMotion.Enter(_layersView.Inspector, _layersView); break;
        }

        if (!_theme.IsIndustrial || from.Width <= 0 || !_tabsBar.IsEffectivelyVisible) return;
        var button = TabButton(tab);
        var to = TabBand(button);
        // Never sweep across labels when the strip wraps to another row.
        if (to.Width <= 0 || Math.Abs(from.Bottom - to.Bottom) > 1 || from == to) return;
        var transform = new MatrixTransform();
        _tabLine.Background = _theme.Signal;
        _tabLine.RenderTransform = transform;
        _tabLine.Opacity = 1;
        _theme.StyleMovingTab(button);
        _tabMotion.Run(button, 230, new(.35, 0, .25, 1), t =>
        {
            if (TabBand(button) != to) { _tabMotion.Stop(); return; }
            double x = from.X + (to.X - from.X) * t;
            double width = from.Width + (to.Width - from.Width) * t;
            _movingLine = new Rect(x, to.Y, width, to.Height);
            transform.Matrix = new Matrix(width, 0, 0, to.Height, x, to.Y);
        }, () =>
        {
            _tabLine.Opacity = 0;
            _movingLine = default;
            button.Classes.Remove("tf-moving-tab");
            _theme.StyleWorkspaceTab(button, tab == _activeTab);
        });
    }
}
