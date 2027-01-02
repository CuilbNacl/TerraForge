using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Merch.Core;
using Merch.Rendering;
using SkiaSharp;
using Svg.Skia;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private sealed class AssetPreview
    {
        public long AssetId;
        public readonly Image Thumb = new() { Width = 52, Height = 40, Stretch = Stretch.Uniform };
        public readonly Image Large = new() { MaxWidth = 310, MaxHeight = 320, Stretch = Stretch.Uniform };
        public readonly TextBlock Title = new() { FontSize = UiTypography.Thumbnail, HorizontalAlignment = HorizontalAlignment.Center };
        public readonly TextBlock Caption = new() { FontSize = UiTypography.Body, MaxWidth = 310, TextTrimming = TextTrimming.CharacterEllipsis };
        public readonly Border Tile = new() { IsVisible = false, CornerRadius = UiMetrics.Tile, BorderThickness = new(1), Padding = new(4) };
        public string Dimensions = "";
        public AssetPreview()
        {
            Tile.Child = new StackPanel { Spacing = 3, Children = { Thumb, Title } };
            ToolTip.SetTip(Tile, new StackPanel { Spacing = 5, Children = { Large, Caption } });
            ToolTip.SetShowDelay(Tile, 220);
        }
        public void Release()
        {
            var old = Thumb.Source as Bitmap;
            Thumb.Source = Large.Source = null;
            old?.Dispose();
        }
    }

    private readonly AssetPreview[] _assetsShown = [new(), new(), new(), new()];
    private readonly WrapPanel _thumbnails = new() { Orientation = Orientation.Horizontal, ItemSpacing = 5, LineSpacing = 5, IsVisible = false };
    private readonly SemaphoreSlim _thumbnailQueue = new(1);
    private readonly TextBlock _assetDetails = new() { FontSize = UiTypography.Small, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

    private void UpdateAssetDetails()
    {
        var visible = _assetsShown.Where(p => p.Tile.IsVisible).ToArray();
        _assetDetails.IsVisible = visible.Length == 1;
        if (visible.Length != 1) return;
        _assetDetails.Foreground = _theme.Muted;
        _assetDetails.Text = visible[0].Dimensions + Environment.NewLine + PT("悬停预览 · 右键管理", "Hover / right-click");
    }

    private void UpdateThumbnails()
    {
        if (_closed) return;
        if (_thumbnails.Children.Count == 0)
        {
            foreach (var preview in _assetsShown) _thumbnails.Children.Add(preview.Tile);
            _thumbnails.Children.Add(_assetDetails);
        }
        Update(_assetsShown[0], _portraitMedia.IsEmpty ? _linkedOriginal : _portraitMedia, PT("正面", "Front"), Path.GetFileName(_portraitFilePath));
        Update(_assetsShown[1], _bgMedia, PT("背景", "BG"), _bgFileName);
        Update(_assetsShown[2], _backImgMedia, PT("背面", "Back"), _backImgFileName);
        Update(_assetsShown[3], _customLogoMedia, "Logo", null);
        _thumbnails.IsVisible = _assetsShown.Any(p => p.Tile.IsVisible);
        UpdateAssetDetails();

        void Update(AssetPreview preview, ImmutableMediaBytes bytes, string title, string? name)
        {
            preview.Tile.IsVisible = !bytes.IsEmpty;
            preview.Title.Foreground = _theme.Muted;
            preview.Tile.Background = _theme.InputBg;
            preview.Tile.BorderBrush = _theme.Border;
            preview.Title.Text = title;
            if (preview.AssetId == bytes.AssetId)
            {
                preview.Caption.Text = $"{name ?? title}   {preview.Dimensions}";
                return;
            }
            preview.Caption.Text = name ?? title;
            preview.AssetId = bytes.AssetId;
            preview.Release();
            preview.Dimensions = "";
            if (!bytes.IsEmpty) _ = LoadThumbnailAsync(preview, bytes, name);
        }
    }

    private async Task LoadThumbnailAsync(AssetPreview preview, ImmutableMediaBytes bytes, string? name)
    {
        await _thumbnailQueue.WaitAsync();
        try
        {
            if (_closed || preview.AssetId != bytes.AssetId) return;
            var (png, dimensions) = await Task.Run(() => DecodeThumbnail(bytes, preview == _assetsShown[3]));
            if (_closed || preview.AssetId != bytes.AssetId) return;
            using var stream = new MemoryStream(png, writable: false);
            preview.Release();
            preview.Thumb.Source = preview.Large.Source = new Bitmap(stream);
            preview.Dimensions = dimensions;
            preview.Caption.Text = $"{name ?? preview.Title.Text}   {dimensions}";
        }
        catch (Exception)
        {
            if (_closed || preview.AssetId != bytes.AssetId) return;
            preview.Dimensions = PT("无法生成缩略图", "Preview unavailable");
            preview.Caption.Text = preview.Dimensions;
        }
        finally { _thumbnailQueue.Release(); if (!_closed) UpdateAssetDetails(); }
    }

    private static (byte[] Png, string Dimensions) DecodeThumbnail(ImmutableMediaBytes bytes, bool logo)
    {
        const int edge = 384;
        using var stream = bytes.OpenReadStream();
        if (logo && System.Text.Encoding.UTF8.GetString(bytes.InternalSpan[..Math.Min(1024, bytes.Length)])
            .Contains("<svg", StringComparison.OrdinalIgnoreCase))
        {
            using var svg = new SKSvg();
            var picture = svg.Load(stream) ?? throw new InvalidDataException();
            var r = picture.CullRect;
            if (r.IsEmpty) throw new InvalidDataException();
            using var image = new SKBitmap(edge, edge);
            using var canvas = new SKCanvas(image);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(edge / 2f, edge / 2f);
            canvas.Scale(edge / Math.Max(r.Width, r.Height));
            canvas.Translate(-r.MidX, -r.MidY);
            canvas.DrawPicture(picture);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return (data.ToArray(), "SVG");
        }
        var (bitmap, w, h) = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(stream, edge);
        using (bitmap)
        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
            return (data.ToArray(), $"{w} × {h} px");
    }
}
