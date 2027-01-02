using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly List<string> _recentColors = [], _favoriteColors = [];
    private readonly Dictionary<TextBox, (Button Dropper, Button Palette)> _paletteButtons = [];
    private readonly Border _samplingLayer = new() { Background = Brushes.Transparent, IsVisible = false,
        Cursor = new Cursor(StandardCursorType.Cross), Focusable = true, FocusAdorner = null };
    private readonly Border _sampleChip = new() { Width = 16, Height = 16, CornerRadius = UiMetrics.Chip };
    private readonly TextBlock _sampleText = new() { Foreground = Brushes.White, FontSize = UiTypography.Body };
    private TextBox? _sampleTarget;

    private void RememberColor(string? raw)
    {
        if (SwatchStore.Normalize(raw) is not { } hex || _recentColors.FirstOrDefault() == hex) return;
        _recentColors.Remove(hex);
        _recentColors.Insert(0, hex);
        if (_recentColors.Count > 12) _recentColors.RemoveAt(12);
        QueuePreferences();
    }

    private void UseColor(TextBox box, string hex)
    {
        box.Text = hex;
        RememberColor(hex);
        if (box == _color || box == _colorBottom) RecordActiveGradient();
    }

    private Control PaletteHeader(TextBlock label, TextBox box)
    {
        var path = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 3,19 L 4,15 14,5 M 10,5 L 19,14 M 18,10 L 21,7 A 3,3 0 0 0 17,3 L 14,6 M 18,10 L 8,20 3,21 Z"),
            Width = 13, Height = 13, Stretch = Stretch.Uniform, StrokeThickness = 1.5
        };
        var dropper = new Button { Content = path, Height = 21, Width = 23 };
        var palette = new Button { Content = "⋯", Height = 21, Width = 22 };
        _paletteButtons.Add(box, (dropper, palette));
        dropper.Click += (_, _) => StartSampling(box);
        palette.Click += (_, _) => ShowPalette(palette, box);
        box.LostFocus += (_, _) => RememberColor(box.Text);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) RememberColor(box.Text); };
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(dropper, 1);
        Grid.SetColumn(palette, 2);
        return new Grid { ColumnDefinitions = new("*,Auto,Auto"), Children = { label, dropper, palette } };
    }

    private void StylePalette()
    {
        foreach (var (dropper, palette) in _paletteButtons.Values)
        {
            ((global::Avalonia.Controls.Shapes.Path)dropper.Content!).Stroke = _theme.Muted;
            foreach (var b in new[] { dropper, palette })
                _theme.StyleSwatchAction(b);
            ToolTip.SetTip(dropper, PT("从正反面画布取色 · Esc 取消", "Sample from the canvas · Esc cancels"));
            ToolTip.SetTip(palette, PT("最近使用与收藏颜色", "Recent and favorite colors"));
        }
    }

    private void ShowPalette(Button owner, TextBox target)
    {
        var panel = new StackPanel { Width = 210, Spacing = 7 };
        var fly = new Flyout { Content = panel };
        void Section(string name, List<string> colors)
        {
            panel.Children.Add(new TextBlock { Text = name, FontSize = UiTypography.Body, FontWeight = FontWeight.SemiBold });
            var row = new WrapPanel { ItemSpacing = 5, LineSpacing = 5 };
            foreach (var color in colors)
            {
                var chip = new Button { Width = 29, Height = 25, Padding = new Thickness(2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                    Content = new Border { Background = Brush.Parse(color), CornerRadius = UiMetrics.Chip } };
                ToolTip.SetTip(chip, color);
                chip.Click += (_, _) => { fly.Hide(); UseColor(target, color); };
                row.Children.Add(chip);
            }
            if (colors.Count == 0) row.Children.Add(new TextBlock { Text = PT("暂无颜色", "No colors yet"), FontSize = UiTypography.Small, Foreground = _theme.Muted });
            panel.Children.Add(row);
        }
        var hex = SwatchStore.Normalize(target.Text);
        bool saved = hex != null && _favoriteColors.Contains(hex);
        var pin = new Button { Content = saved ? PT("★ 取消收藏", "★ Remove favorite") : PT("☆ 收藏当前颜色", "☆ Favorite current color"),
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = hex != null && (saved || _favoriteColors.Count < 24) };
        pin.Click += (_, _) =>
        {
            if (hex == null) return;
            if (saved) _favoriteColors.Remove(hex);
            else _favoriteColors.Insert(0, hex);
            SavePrefs();
            fly.Hide();
        };
        panel.Children.Add(pin);
        Section(PT("最近使用", "Recent"), _recentColors);
        Section(PT("收藏", "Favorites") + $"  {_favoriteColors.Count}/24", _favoriteColors);
        fly.ShowMenuAt(owner);
    }

    private void ConfigureSampler()
    {
        var badge = new Border { IsHitTestVisible = false, Background = _theme.Editor.SamplingBackground, CornerRadius = UiMetrics.Tile,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(8, 5), Child = new StackPanel { Spacing = 7, Orientation = Orientation.Horizontal,
                Children = { _sampleChip, _sampleText } } };
        _samplingLayer.Child = badge;
        _cardsHost.Children.Add(_samplingLayer);
        _samplingLayer.PointerMoved += (_, e) =>
        {
            var p = e.GetPosition(_cardsHost);
            var hex = SampleAt(p);
            _sampleChip.Background = hex == null ? Brushes.Transparent : Brush.Parse(hex);
            _sampleText.Text = hex ?? PT("请选择有颜色的区域", "Choose a colored pixel");
            badge.RenderTransform = new TranslateTransform(Math.Clamp(p.X + 16, 0, Math.Max(0, _cardsHost.Bounds.Width - 190)), Math.Max(0, p.Y - 38));
        };
        _samplingLayer.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            var props = e.GetCurrentPoint(_samplingLayer).Properties;
            if (props.IsRightButtonPressed) { StopSampling(); return; }
            if (!props.IsLeftButtonPressed || _sampleTarget is not { } target || SampleAt(e.GetPosition(_cardsHost)) is not { } hex) return;
            StopSampling();
            UseColor(target, hex);
        };
        _samplingLayer.LostFocus += (_, _) => StopSampling();
    }

    private string? SampleAt(Point point)
    {
        if (_renderedRevision != _revision || _result == null || _previewErrorBanner.IsVisible) return null;
        bool back = _overlay.HasBackCard && _overlay.BackCardRect.Contains(point);
        var rect = back ? _overlay.BackCardRect : _overlay.FrontCardRect;
        var image = back ? _result.BackPreview : _result.Preview;
        if (image == null || rect.Width <= 0 || rect.Height <= 0) return null;
        return ParameterInput.Sample(image, (point.X - rect.X) / rect.Width, (point.Y - rect.Y) / rect.Height);
    }

    private void StartSampling(TextBox target)
    {
        if (LayoutBusy || _activeTab != PreviewTab.Cards || _result == null || _renderedRevision != _revision || _previewErrorBanner.IsVisible)
        {
            SetStatus(en => I18n.T(en, "请在正反面预览渲染完成后取色。", "Wait for the front/back preview before sampling."));
            return;
        }
        _sampleTarget = target;
        _sampleChip.Background = Brushes.Transparent;
        _sampleText.Text = PT("单击取色 · Esc 取消", "Click to sample · Esc cancels");
        _samplingLayer.IsVisible = true;
        _samplingLayer.Focus();
    }

    private void StopSampling()
    {
        _sampleTarget = null;
        _samplingLayer.IsVisible = false;
    }
}
