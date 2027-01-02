using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Merch.Core;
using Merch.Rendering;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly BrowseHistory _browse;
    private readonly Button _allTemplates = new() { Focusable = false, Margin = new Thickness(4,1,0,1) };
    private readonly SemaphoreSlim _styleQueue = new(1);
    private RenderService? _styleRenderer;
    private int _pendingStyles;
    private sealed record StyleImages(RgbaBuffer Front, RgbaBuffer? Back);
    private readonly Dictionary<string,StyleImages> _styleCache = new(StringComparer.OrdinalIgnoreCase);
    private long _stylePortrait = -1;
    private ImmutableMediaBytes CurrentFront => _portraitMedia.IsEmpty ? _linkedOriginal : _portraitMedia;

    private static DocumentSnapshot TemplateDefaults(TemplateDefinition template, AkmtManifest? extManifest) =>
        extManifest != null
                ? new DocumentSnapshot(template.TemplateId)
                {
                    EnglishName = !string.IsNullOrWhiteSpace(extManifest.DefaultEnglishName) ? extManifest.DefaultEnglishName : "AMIYA",
                    BadgeDataNo = !string.IsNullOrWhiteSpace(extManifest?.DefaultBadgeDataNo) ? extManifest.DefaultBadgeDataNo : "R001",
                    FactionText = !string.IsNullOrWhiteSpace(extManifest?.DefaultFactionText) ? extManifest.DefaultFactionText : "RHODES ISLAND",
                    ColorTop = extManifest?.DefaultColorTop ?? "#dce16a",
                    ColorBottom = extManifest?.DefaultColorBottom ?? "#5b9028",
                    As25BottomColorLeft = extManifest?.DefaultBottomColorLeft ?? extManifest?.DefaultColorTop ?? "#dce16a",
                    As25BottomColorRight = extManifest?.DefaultBottomColorRight ?? extManifest?.DefaultColorBottom ?? "#5b9028"
                }
                : new DocumentSnapshot(template.TemplateId);

    private TemplateEntry Describe(TemplateDefinition template)
    {
        string id = template.Id;
        var pkg = id.StartsWith("ext:",StringComparison.OrdinalIgnoreCase) ? _akmtStore.TryGet(id) : null;
        string tags = pkg == null ? "" : $"{pkg.Manifest.Version} {pkg.Manifest.StudioPreset} " +
            (pkg.IsInstalled ? "已导入 imported" : "本地 local") +
            (pkg.Manifest.SplitFrontLayers ? " 分层 split" : "");
        if (SupportsBackgroundLayer(id)) tags += " 背景 background";
        if (SupportsBackImage(id)) tags += " 背面立绘 back";
        if (SupportsCustomLogo(id)) tags += " 自定义 logo";
        return new(template,tags);
    }

    private string TemplateName(TemplateDefinition t) => _english ? t.EnglishName : t.ChineseName;
    private string Origin(TemplateEntry item)
    {
        if (!item.External) return PT("内置","Built-in");
        var pkg = _akmtStore.TryGet(item.Template.Id);
        return (pkg?.IsInstalled == true ? PT("已导入","Imported") : PT("本地","Local")) + " AKMT · v" + pkg?.Manifest.Version;
    }

    private string Specifications(TemplateEntry item) => item.Size + PT(" · 厚 "," · Thickness ") + $"{item.Template.ThicknessMm:0.##} mm";

    // One render at a time, never sharing the working renderer or changing the selected document.
    // Use immutable source bytes so that switching templates, relinking or undo cannot mutate this job.
    private async Task<StyleImages?> StylePreviewAsync(TemplateEntry entry, CancellationToken token)
    {
        var front = CurrentFront;
        var template = entry.Template;
        var pkg = entry.External ? _akmtStore.TryGet(template.Id) : null;
        if (entry.External && pkg == null) return null;
        _pendingStyles++;
        bool acquired = false;
        try
        {
            await _styleQueue.WaitAsync(token);
            acquired = true;
            bool Current() => !_closed && !token.IsCancellationRequested && CurrentFront.AssetId == front.AssetId &&
                (!entry.External || ReferenceEquals(pkg,_akmtStore.TryGet(template.Id)));
            if (!Current()) return null;
            if (_stylePortrait != front.AssetId)
            {
                _stylePortrait = front.AssetId;
                _styleCache.Clear();
            }
            if (_styleCache.TryGetValue(template.Id,out var cached)) return cached;
            var snapshot = TemplateDefaults(template,pkg?.Manifest) with
            {
                PortraitAsset = front, PortraitRevision = front.AssetId, PortraitMaxDecodeEdge = 512
            };
            var images = await Task.Run(() =>
            {
                var renderer = _styleRenderer ??= new RenderService();
                var result = renderer.RenderPreview(snapshot,_assets,pkg,maxPreviewEdge:320);
                return result.Diagnostic == null ? new StyleImages(result.Preview,result.BackPreview) : null;
            },token);
            if (!Current() || images == null) return null;
            if (_styleCache.Count >= 24) _styleCache.Remove(_styleCache.Keys.First());
            _styleCache[template.Id] = images;
            return images;
        }
        finally
        {
            // Share the decoded portrait across the current batch only. Waiters can cancel before acquiring.
            if (acquired) _styleQueue.Release();
            if (--_pendingStyles == 0)
            {
                _styleRenderer?.Dispose();
                _styleRenderer = null;
            }
        }
    }

    private TextBlock BrowseLabel(string content, double size = 11, bool strong = false) => new()
    {
        Text = content, Foreground = strong ? _theme.Text : _theme.Muted, FontSize = size,
        FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Control StyleFrame(TemplateEntry entry, bool large)
    {
        var left = new Image { Stretch = Stretch.Uniform };
        var right = new Image { Stretch = Stretch.Uniform };
        var message = BrowseLabel(PT("正在生成预览…","Rendering…"));
        message.HorizontalAlignment = HorizontalAlignment.Center;
        var pair = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 7, Children = { left,right } };
        Grid.SetColumn(right,1);
        var frame = new Border { Background = _theme.StageBg, Padding = new Thickness(6), Height = large ? 214 : 114,
            CornerRadius = _theme.FrameRadius(UiMetrics.Tile), Child = new Grid { Children = { pair,message } } };
        CancellationTokenSource? job = null;
        frame.AttachedToVisualTree += async (_,_) =>
        {
            job = new CancellationTokenSource();
            var token = job.Token;
            message.Text = PT("正在生成预览…","Rendering…");
            try
            {
                var images = await StylePreviewAsync(entry,token);
                if (token.IsCancellationRequested || _closed) return;
                if (images == null) { message.Text = PT("预览不可用","Preview unavailable"); return; }
                left.Source = MakeBitmap(images.Front);
                if (images.Back != null) right.Source = MakeBitmap(images.Back);
                else Grid.SetColumnSpan(left,2);
                message.Text = "";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested || _closed) return;
                message.Text = PT("预览不可用","Preview unavailable");
                System.Diagnostics.Debug.WriteLine(ex);
            }
        };
        frame.DetachedFromVisualTree += (_,_) =>
        {
            job?.Cancel();
            job?.Dispose();
            job = null;
            foreach (var image in new[] { left,right })
            {
                var old = image.Source as Bitmap;
                image.Source = null;
                old?.Dispose();
            }
        };
        return frame;
    }

    private void RefreshStyleTip(Button button, TemplateDefinition template)
    {
        var entry = Describe(template);
        var info = new StackPanel { Spacing = 5, Width = 278, Children = {
            _theme.PopupHeading(BrowseLabel(TemplateName(template),13,true), "TPL"), StyleFrame(entry,true),
            BrowseLabel(Origin(entry) + " · " + entry.Pixels), BrowseLabel(Specifications(entry)),
            BrowseLabel(PT("默认样式 · 右键收藏或取消收藏","Default style · Right-click to toggle favorite")) } };
        ToolTip.SetTip(button,new Border { Background = _theme.Panel, Padding = new Thickness(8), Child = info });
    }

    private void InstallStyleTip(Button button,TemplateDefinition template)
    {
        RefreshStyleTip(button, template);
        ToolTip.SetShowDelay(button,350);
        button.PointerPressed += (_,e) =>
        {
            if (!e.GetCurrentPoint(button).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            if (_theme.IsIndustrial) ToolTip.SetIsOpen(button, false);
            var menu = new ContextMenu();
            var favorite = new MenuItem { Header = StarLabel(template.Id) };
            favorite.Click += (_,_) => ToggleFavorite(template.Id);
            menu.Items.Add(favorite);
            menu.Open(button);
        };
    }
}
