using System.IO.Compression;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Merch.Core;
using Merch.Rendering;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private DateTime? _recoveryTime;
    private int _projectGeneration;
    private readonly TextBlock _projectLabel = new() { FontSize = UiTypography.Small, MaxWidth = 172, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _saveLabel = new() { FontSize = UiTypography.Small };
    private readonly TextBlock _recoveryLabel = new() { FontSize = UiTypography.Small };
    private string ProjectName => _projectPath == null ? PT("未命名工程", "Untitled") : Path.GetFileNameWithoutExtension(_projectPath);
    private string SaveState => _saving ? PT("正在保存…", "Saving…") : _dirtyProject ? PT("未保存", "Unsaved") :
        _projectPath == null ? PT("尚未保存", "New") : PT("已保存", "Saved");
    private string RecoveryText => _recoveryTime is { } time ? PT("恢复副本 ", "Recovery ") + time.ToString("HH:mm:ss") : "";

    private Control ProjectStrip()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center,
            Children = { _projectLabel, _saveLabel, _recoveryLabel } };
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            ProjectMenu();
        };
        return row;
    }

    private void RefreshProjectState()
    {
        _projectLabel.Text = ProjectName;
        _projectLabel.Foreground = _theme.Text;
        _saveLabel.Text = SaveState;
        _saveLabel.Foreground = _dirtyProject ? _theme.Accent : _theme.Muted;
        _recoveryLabel.Text = RecoveryText;
        _recoveryLabel.IsVisible = _recoveryTime.HasValue;
        _recoveryLabel.Foreground = _theme.Muted;
        ToolTip.SetTip(_projectLabel, _projectPath ?? PT("点击打开工程菜单", "Open project menu"));
        ToolTip.SetTip(_recoveryLabel, _recoveryTime?.ToString("G") + PT(" · 仅本机自动恢复副本", " · Local recovery copy only"));
        ToolTip.SetTip(_projectButton, ProjectName + " · " + SaveState + "\n" +
            PT("完整工程 .tfproj 包含素材与草稿，外部模板需单独安装。", "Projects (.tfproj) include images and drafts. Install external templates separately."));
    }

    // Optional image uses the existing v1 media format. A missing thumbnail must never block saving.
    private static void AddProjectThumbnail(Project project, RgbaBuffer preview)
    {
        if (project.Images.Count >= 256 || project.Images.Values.Sum(x => (long)x.Length) > (1535L << 20)) return;
        try
        {
            double scale = Math.Min(1, 160d / Math.Max(preview.Width, preview.Height));
            int w = Math.Max(1, (int)Math.Round(preview.Width * scale));
            int h = Math.Max(1, (int)Math.Round(preview.Height * scale));
            using var thumb = new SKBitmap(w, h);
            var pin = GCHandle.Alloc(preview.Pixels, GCHandleType.Pinned);
            try
            {
                using var source = new SKBitmap();
                if (!source.InstallPixels(new SKImageInfo(preview.Width, preview.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul),
                    pin.AddrOfPinnedObject(), preview.Width * 4)) return;
                using var image = SKImage.FromBitmap(source);
                using var canvas = new SKCanvas(thumb);
                canvas.Clear(SKColors.Transparent);
                canvas.DrawImage(image, SKRect.Create(w, h), new SKSamplingOptions(SKFilterMode.Linear));
            }
            finally { pin.Free(); }
            using var png = thumb.Encode(SKEncodedImageFormat.Png, 95);
            project.Images["preview"] = ImmutableMediaBytes.FromCopy(png.AsSpan());
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private static byte[]? ReadProjectThumbnail(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("preview") ?? archive.GetEntry("front");
        if (entry == null || entry.Length is <= 0 or > (16L << 20)) return null;
        using var source = entry.Open();
        using var stream = new MemoryStream((int)entry.Length);
        stream.SetLength(entry.Length);
        source.ReadExactly(stream.GetBuffer().AsSpan(0, (int)entry.Length));
        var (bitmap, _, _) = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(stream, 160);
        using (bitmap)
        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 95)) return data.ToArray();
    }

    private Button RecentProjectButton(string path)
    {
        var image = new Image { Width = 48, Height = 46, Stretch = Stretch.Uniform };
        var placeholder = BrowseLabel("TF", 12, true);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        var thumb = new Grid { Background = _theme.StageBg, Children = { placeholder, image } };
        var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = {
            BrowseLabel(Path.GetFileName(path), 12, true), BrowseLabel(Path.GetDirectoryName(path) ?? "") } };
        var location = (TextBlock)labels.Children[1];
        var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, Children = { thumb, labels } };
        Grid.SetColumn(labels, 1);
        var button = BrowseButton("");
        button.Content = row;
        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTip.SetTip(button, path);
        bool detached = false;
        button.AttachedToVisualTree += async (_, _) =>
        {
            await _thumbnailQueue.WaitAsync();
            try
            {
                if (detached || _closed) return;
                if (!await Task.Run(() => File.Exists(path)))
                {
                    location.Text = PT("找不到工程文件", "Project file not found");
                    button.IsEnabled = false;
                    return;
                }
                if (detached || _closed) return;
                var png = await Task.Run(() => ReadProjectThumbnail(path));
                if (detached || _closed || png == null) return;
                using var stream = new MemoryStream(png, false);
                image.Source = new Bitmap(stream);
                placeholder.IsVisible = false;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally { _thumbnailQueue.Release(); }
        };
        button.DetachedFromVisualTree += (_, _) =>
        {
            detached = true;
            var old = image.Source as Bitmap;
            image.Source = null;
            old?.Dispose();
        };
        return button;
    }
}
