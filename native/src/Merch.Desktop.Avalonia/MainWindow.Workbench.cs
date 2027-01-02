using Avalonia;
using Avalonia.Platform;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly Image _appMark = new() { Width = 32, Height = 32, IsVisible = false };
    private readonly TextBlock _editionLine = new() { FontSize = 10, LetterSpacing = 1.6,
        FontWeight = FontWeight.Bold, IsVisible = false };
    private readonly TextBlock _templateIndex = new() { FontFamily = UiTypography.ColorValue,
        VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Bold, FontSize = 12,
        Margin = new(6, 0, 10, 0), IsVisible = false };
    private readonly Border _registration = new() { Height = 3, IsVisible = false, IsHitTestVisible = false };
    private readonly List<Border> _sectionHeaders = [];

    private void ApplyWorkbench()
    {
        bool industrial = _theme.IsIndustrial;
        if (industrial && _appMark.Source == null)
        {
            var path = Path.Combine(_assets, "shared", "app-icon.png");
            try
            {
                using var input = File.OpenRead(path);
                _appMark.Source = Bitmap.DecodeToWidth(input, 96, BitmapInterpolationMode.HighQuality);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A missing optional header image should not prevent opening the editor.
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        _appMark.IsVisible = industrial && _appMark.Source != null;
        _editionLine.IsVisible = _registration.IsVisible = _templateIndex.IsVisible = industrial;
        _editionLine.Text = _catalog.Edition == Edition.Lite ? "TERRAFORGE   /   LITE" : "TERRAFORGE   /   FULL";
        _editionLine.Foreground = _theme.Signal;
        _templateIndex.Foreground = _theme.Text;
        _registration.Background = _theme.RegistrationLine();
        _templateSwitchBox.HorizontalAlignment = industrial ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _templateSwitchBox.Background = industrial ? _theme.TabsBg : _theme.InputBg;
        _templateSwitchBox.BorderBrush = industrial ? Brushes.Transparent : _theme.Border;
        _brandTitle.Foreground = industrial ? Brushes.White : _theme.Text;
        _brandBadge.Background = industrial ? Brush.Parse("#353639") : _theme.AccentTint;
        _brandBadgeText.Foreground = industrial ? Brushes.White : _theme.Accent;
        _statusDot.CornerRadius = industrial ? default : UiMetrics.Circle;
        _statusDot.Background = industrial ? _theme.Signal : _theme.Accent;
        _statusDot.BorderThickness = industrial ? new Thickness(1) : default;
        _statusDot.BorderBrush = _theme.AccentInk;
        _frontCardBorder.CornerRadius = _backCardBorder.CornerRadius = _quickBar.CornerRadius =
            industrial ? new CornerRadius(2) : UiMetrics.Toolbar;
        _navigatorHost.CornerRadius = industrial ? new CornerRadius(2) : UiMetrics.Toolbar;
        for (int i = 0; i < _sectionHeaders.Count; i++)
        {
            var header = _sectionHeaders[i];
            header.Background = industrial ? _theme.TabsBg : null;
            // Keep the title, checkbox and action buttons above the contour band.
            var row = (Grid)header.Child!;
            if (row.Children[0] is InspectorTerrain) row.Children.RemoveAt(0);
            if (industrial)
            {
                var pattern = new InspectorTerrain(_theme, i + 1) { Margin = new(-8, -4) };
                Grid.SetColumnSpan(pattern, 3);
                row.Children.Insert(0, pattern);
            }
            header.Margin = industrial ? new Thickness(-10, -9, -10, 0) : default;
            header.Padding = industrial ? new Thickness(8, 4) : default;
        }
        foreach (var button in new[] { _projectButton, _helpButton, _langBtn, _themeBtn,
            _libraryBtn, _exportCfgBtn, _importCfgBtn, _png, _psd, _advancedExport })
        {
            button.Classes.Set("tf-command", industrial);
            if (industrial) _theme.StyleCommand(button);
        }
        if (industrial)
        {
            _topbar.Background = Brush.Parse("#191a1c");
            foreach (var d in _dividers) d.Background = Brush.Parse("#515255");
        }
        SizeBrand();
        WorkbenchLabels();
    }

    private void SizeBrand()
    {
        bool industrial = _theme.IsIndustrial;
        _brandBadge.IsVisible = Bounds.Width >= (industrial ? 1240 : 1160);
        _brandTitle.MaxWidth = Math.Clamp(Bounds.Width - (industrial ? 835 : 770), 114, 340);
    }

    private void WorkbenchLabels()
    {
        _theme.CommandLabel(_tabCardsBtn, PT("正反面预览", "Front / Back"), WorkbenchIcon.Faces);
        _theme.CommandLabel(_tabPromoBtn, PT("宣传拼版", "Promo Sheet"), WorkbenchIcon.Sheet);
        _theme.CommandLabel(_tab3dBtn, PT("3D 亚克力", "3D Acrylic"), WorkbenchIcon.Cube);
        _theme.CommandLabel(_tabLayersBtn, PT("图层检查", "Layers"), WorkbenchIcon.Layers);
        _theme.CommandLabel(_tabCutoutBtn, PT("抠图工作台", "Cutout Studio"), WorkbenchIcon.Pen);
        _theme.CommandLabel(_exportBoth, PT("一键全部导出", "Export Both"), WorkbenchIcon.Export);
    }
}
