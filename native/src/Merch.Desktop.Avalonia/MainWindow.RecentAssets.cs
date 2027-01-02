using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Merch.Core;
using Merch.Rendering;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private void ShowRecentAssets(ImportSlotKind? target = null)
    {
        if (_closed || LayoutBusy || _activeTab != PreviewTab.Cards) return;
        var title = BrowseLabel(target == null ? PT("最近素材", "Recent assets") : SlotName(target.Value), 15, true);
        var clear = BrowseButton(PT("清空记录", "Clear list"));
        var header = new Grid { ColumnDefinitions = new("*,Auto"), Children = { _theme.PopupHeading(title, "IMG"), clear }, ColumnSpacing = _theme.IsIndustrial ? 8 : 0 };
        Grid.SetColumn(clear, 1);
        var rows = new StackPanel { Spacing = 5 };
        Control anchor = _recentAssets.IsEffectivelyVisible ? _recentAssets : _thumbnails;
        var space = BrowserSpace(anchor);
        var scroll = new WheelScrollViewer { Content = rows, MaxHeight = Math.Clamp(Bounds.Height - 300, 160, 420),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var note = BrowseLabel(PT("仅记录路径和用途，移除记录不会删除原文件。", "Paths and roles only. Removing entries keeps your files."));
        Grid.SetRow(scroll, 1);
        Grid.SetRow(note, 2);
        var panel = new Grid { Background = _theme.Panel, Width = Math.Min(610, space.Width), MaxHeight = space.Height,
            RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8, Children = { header, scroll, note } };
        var fly = new Flyout { Content = panel };
        fly.FlyoutPresenterClasses.Add("tf-browser");
        if (_theme.IsIndustrial) _theme.StyleMedia(clear, danger: true);
        clear.IsVisible = target == null;
        clear.Click += (_, _) => { _browse.ClearAssets(); Changed(); };
        void Changed()
        {
            QueuePreferences();
            if (_browse.Assets.Count == 0) fly.Hide();
            RefreshAssetActions();
        }
        foreach (var entry in _browse.Assets.Where(a => target == null || BrowseHistory.Accepts(a.Path, target.Value))
            .DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase))
        {
            var path = entry.Path;
            var name = BrowseLabel(Path.GetFileName(path), 12, true);
            var info = BrowseLabel(SlotName(entry.Slot) + " · " + Path.GetDirectoryName(path));
            var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, info } };
            ToolTip.SetTip(caption, path);
            var remove = BrowseButton("×");
            if (_theme.IsIndustrial) _theme.StyleSmallDanger(remove);
            ToolTip.SetTip(remove, PT("移除记录", "Forget file"));
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, IsEnabled = false };
            foreach (var slot in Enum.GetValues<ImportSlotKind>().OrderByDescending(s => s == entry.Slot))
            {
                if (target != null && slot != target || !SupportsSlot(slot) || !BrowseHistory.Accepts(path, slot)) continue;
                var button = BrowseButton(SlotName(slot), slot == entry.Slot);
                if (path.EndsWith(".psd", StringComparison.OrdinalIgnoreCase))
                {
                    if (slot == ImportSlotKind.FrontPortrait) button.Content = PT("拆分 PSD", "Split PSD");
                    if (slot == ImportSlotKind.Background) button.Content = PT("合并背景", "Flat BG");
                }
                button.Click += async (_, _) => { fly.Hide(); await ReuseAssetAsync(path, slot); };
                actions.Children.Add(button);
            }
            if (actions.Children.Count == 0) actions.Children.Add(BrowseLabel(PT("模板不支持", "Unsupported")));
            var image = new Image { Stretch = Stretch.Uniform, Width = 46, Height = 44 };
            var kind = BrowseLabel(Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
            kind.HorizontalAlignment = HorizontalAlignment.Center;
            var thumb = new Grid { Children = { kind, image } };
            var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 7,
                Children = { thumb, caption, actions, remove } };
            for (int i = 0; i < grid.Children.Count; i++) Grid.SetColumn(grid.Children[i], i);
            var row = new Border { Child = grid, Padding = new Thickness(6), Background = _theme.PanelAlt, CornerRadius = _theme.FrameRadius(UiMetrics.Tile) };
            rows.Children.Add(row);
            remove.Click += (_, _) =>
            {
                foreach (var a in _browse.Assets.Where(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)).ToArray())
                    _browse.Forget(a);
                rows.Children.Remove(row);
                if (rows.Children.Count == 0) fly.Hide();
                Changed();
            };
            bool closed = false;
            row.DetachedFromVisualTree += (_, _) =>
            {
                closed = true;
                var old = image.Source as Bitmap;
                image.Source = null;
                old?.Dispose();
            };
            row.AttachedToVisualTree += async (_, _) =>
            {
                await _thumbnailQueue.WaitAsync();
                try
                {
                    if (closed || _closed) return;
                    bool exists = await Task.Run(() => File.Exists(path));
                    if (closed || _closed) return;
                    if (!exists) { info.Text = PT("找不到原文件", "File not found"); return; }
                    actions.IsEnabled = true;
                    if (Path.GetExtension(path).ToLowerInvariant() is ".psd" or ".svg") return;
                    var png = await Task.Run(() =>
                    {
                        using var stream = File.OpenRead(path);
                        var (bitmap, _, _) = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(stream, 96);
                        using (bitmap)
                        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100)) return data.ToArray();
                    });
                    if (closed || _closed) return;
                    using var input = new MemoryStream(png, writable: false);
                    image.Source = new Bitmap(input);
                    kind.IsVisible = false;
                }
                catch (Exception) { actions.IsEnabled = false; info.Text = PT("无法读取图片", "Cannot read image"); }
                finally { _thumbnailQueue.Release(); }
            };
        }
        if (rows.Children.Count == 0) rows.Children.Add(BrowseLabel(PT("暂无可用素材", "No compatible assets")));
        fly.ShowMenuAt(anchor);
    }
}
