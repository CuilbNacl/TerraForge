using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Merch.Core;
using Merch.Rendering;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    internal Task LeaveEditorAsync() => SwitchTabAsync(PreviewTab.Cards);
}

internal sealed partial class CutoutStudioView
{
    private Control _outputSection = null!;
    private void ConfigureDetail()
    {
        var path = _fullSourcePath;
        var token = _sourceToken;
        var bytes = _fullSourceBytes;
        var levels = _fullSourceApplyLevels;
        var (black, white, gamma) = (_fullSourceAlphaBlack, _fullSourceAlphaWhite, _fullSourceAlphaGamma);
        _canvas.ConfigureDetail(() =>
        {
            using Stream input = path != null ? PortraitSourceValidator.OpenVerified(path, token) : bytes.OpenReadStream();
            var full = BitmapDecodeCache.DecodeStreamBounded(input, 0);
            try
            {
                if (levels) BitmapDecodeCache.ApplyAlphaLevelsLut(full, black, white, gamma);
                full.SetImmutable();
                return full;
            }
            catch { full.Dispose(); throw; }
        });
    }
    private void ShowZoom(Button button) => EditorMenus.Zoom(button, _english, _canvas.CamScale, 4, 3200,
        scale => { _canvas.ZoomTo(scale); _canvas.Focus(); });
    private void ShowBackdrop(Button button)
    {
        var panel = new StackPanel { Spacing = 6 };
        var fly = new Flyout { Content = panel };
        void Set(string color) { _canvas.SetBackdrop(color); fly.Hide(); }
        var presets = new WrapPanel { ItemSpacing = 4 };
        foreach (string value in new[]{"", "#000000", "#808080", "#ffffff"})
        {
            var item = new Button { Width = 42, Height = 30, Background = value == "" ? _theme.Checkerboard : Brush.Parse(value) };
            ToolTip.SetTip(item, value == "" ? T("透明棋盘格", "Checkerboard") : value);
            item.Click += (_,_) => Set(value);
            presets.Children.Add(item);
        }
        var input = new TextBox { Text = _canvas.Backdrop, PlaceholderText = "#RRGGBB", MaxLength = 7 };
        var apply = new Button { Content = T("自定义", "Custom") };
        apply.Click += (_,_) => { if (input.Text is { Length: 7 } hex && Color.TryParse(hex,out _)) Set(hex); };
        panel.Children.Add(presets);
        panel.Children.Add(EditorMenus.Row(input,apply));
        panel.Children.Add(new TextBlock { Text = T("仅影响预览 · 按住 Q 对比原图", "Preview only · Hold Q for original") });
        fly.ShowMenuAt(button);
    }
}
