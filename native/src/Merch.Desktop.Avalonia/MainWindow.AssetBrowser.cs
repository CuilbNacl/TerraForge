using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly Button _recentAssets = new(), _reuseBackground = new(), _reuseLogo = new();
    private readonly WrapPanel _assetActions = new() { ItemSpacing = 5, LineSpacing = 4 };
    private readonly ConditionalWeakTable<ImmutableMediaBytes, RecentAsset> _assetOrigins = new();

    private void WireAssetBrowser()
    {
        _assetActions.Children.Add(_recentAssets);
        _assetActions.Children.Add(_reuseBackground);
        _assetActions.Children.Add(_reuseLogo);
        _recentAssets.Click += (_, _) => ShowRecentAssets();
        foreach (var button in new[] { _reuseBackground, _reuseLogo })
            button.Click += async (_, _) =>
            {
                if (button.Tag is RecentAsset asset) await ReuseAssetAsync(asset.Path, asset.Slot);
            };
        Bind(_assetsShown[0], ImportSlotKind.FrontPortrait, _importPortraitBtn, _clearPortraitBtn);
        Bind(_assetsShown[1], ImportSlotKind.Background, _skinpassBgDropBtn, _clearBgBtn);
        Bind(_assetsShown[2], ImportSlotKind.BackImage, _importBackImgBtn, _clearBackImgBtn);
        Bind(_assetsShown[3], ImportSlotKind.CustomLogo, _importCustomLogoBtn, null);

        void Bind(AssetPreview preview, ImportSlotKind slot, Button replace, Button? clear)
        {
            preview.Tile.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(preview.Tile).Properties.IsRightButtonPressed || !CanReuse(slot)) return;
                e.Handled = true;
                ToolTip.SetIsOpen(preview.Tile, false);
                var menu = new ContextMenu();
                void Add(string title, Action action)
                {
                    var item = new MenuItem { Header = title };
                    item.Click += (_, _) => { if (CanReuse(slot)) action(); };
                    menu.Items.Add(item);
                }
                Add(PT("替换", "Replace ") + SlotName(slot) + "…", () => replace.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                Add(PT("从最近素材选择…", "Choose from recent…"), () => ShowRecentAssets(slot));
                Add(PT("清除", "Clear ") + SlotName(slot), () =>
                {
                    if (clear != null) clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else ClearCustomLogo();
                });
                menu.Open(preview.Tile);
            };
        }
    }

    private void RememberAsset(string path, ImportSlotKind slot, ImmutableMediaBytes media)
    {
        if (media.IsEmpty) return;
        _assetOrigins.AddOrUpdate(media, new(Path.GetFullPath(path), slot));
        _browse.Remember(path, slot);
        QueuePreferences();
    }

    private string SlotName(ImportSlotKind slot) => slot switch
    {
        ImportSlotKind.FrontPortrait => PT("正面立绘", "Front"),
        ImportSlotKind.BackImage => PT("背面立绘", "Back"),
        ImportSlotKind.Background => PT("背景", "BG"),
        _ => "Logo"
    };

    private bool SupportsSlot(ImportSlotKind slot) => _selectedTemplate is { } t && slot switch
    {
        ImportSlotKind.Background => SupportsBackgroundLayer(t.Id),
        ImportSlotKind.CustomLogo => SupportsCustomLogo(t.Id),
        ImportSlotKind.BackImage => SupportsBackImage(t.Id),
        _ => slot == ImportSlotKind.FrontPortrait
    };

    private bool CanReuse(ImportSlotKind slot) => !_closed && !LayoutBusy && _activeTab == PreviewTab.Cards && SupportsSlot(slot);

    private void RefreshAssetActions()
    {
        string label = PT("最近素材", "Recent");
        if (_recentAssets.Tag as string != label || _recentAssets.Foreground != _theme.Text)
        {
            _recentAssets.Tag = label;
            _recentAssets.Content = DropdownLabel(label, _theme.Muted);
            global::Avalonia.Automation.AutomationProperties.SetName(_recentAssets, label);
        }
        _assetActions.IsVisible = _activeTab == PreviewTab.Cards && _browse.Assets.Count > 0;
        StyleBrowseButton(_recentAssets, false);
        SetQuick(_reuseBackground, ImportSlotKind.Background, _bgMedia, PT("复用背景", "Reuse BG"));
        SetQuick(_reuseLogo, ImportSlotKind.CustomLogo, _customLogoMedia, PT("复用 Logo", "Reuse Logo"));

        void SetQuick(Button button, ImportSlotKind slot, ImmutableMediaBytes current, string title)
        {
            _assetOrigins.TryGetValue(current, out var origin);
            var previous = _browse.Assets.FirstOrDefault(a => a.Slot == slot &&
                !string.Equals(a.Path, origin?.Path, StringComparison.OrdinalIgnoreCase));
            button.IsVisible = previous != null && SupportsSlot(slot);
            button.Tag = previous;
            button.Content = title;
            StyleBrowseButton(button, false);
            ToolTip.SetTip(button, previous?.Path);
        }
    }

    private void AssignCustomLogo(ImmutableMediaBytes media, string name)
    {
        _customLogoMedia = media;
        switch (_selectedTemplate?.Id)
        {
            case "ram": _logoMode.SelectedIndex = (int)LogoMode.Image; break;
            case "hangtag":
            case "skinpass": SelectChoice(_brandSelect, "custom"); break;
            default: SelectChoice(_factionSelect, "custom"); break;
        }
    }

    private void ClearCustomLogo()
    {
        _importCoordinator.InvalidateSlot(ImportSlotKind.CustomLogo);
        _customLogoMedia = ImmutableMediaBytes.Empty;
        if (_selectedTemplate?.Id == "ram")
        {
            if (_logoMode.SelectedIndex == (int)LogoMode.Image) _logoMode.SelectedIndex = (int)LogoMode.Default;
        }
        else
        {
            var box = _selectedTemplate?.Id is "skinpass" or "hangtag" ? _brandSelect : _factionSelect;
            if (box.SelectedItem is ChoiceOption { Value: "custom" }) box.SelectedIndex = 0;
        }
        ClearDragLayers();
        UpdatePortraitLabels();
        Schedule();
    }

    private async Task ReuseAssetAsync(string path, ImportSlotKind slot)
    {
        if (!CanReuse(slot) || !BrowseHistory.Accepts(path, slot)) return;
        path = Path.GetFullPath(path);
        if (!_browse.Assets.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        if (!File.Exists(path))
        {
            SetStatus(en => I18n.T(en, "找不到原文件，已保留当前素材", "File not found. Current asset kept."));
            return;
        }
        switch (slot)
        {
            case ImportSlotKind.FrontPortrait: await HandleDroppedFileAsync(path); break;
            case ImportSlotKind.BackImage: await HandleDroppedBackImageAsync(path); break;
            case ImportSlotKind.Background:
                if (path.EndsWith(".psd", StringComparison.OrdinalIgnoreCase))
                    await LoadFlattenedPsdBackgroundAsync(path, _selectedTemplate!.Id, _importCoordinator.BeginRequest(slot));
                else await HandleDroppedBgOrPsdAsync(path);
                break;
            case ImportSlotKind.CustomLogo:
                await PickImageAsync(slot, AssignCustomLogo, _ => "Logo",
                    (en, fn) => I18n.T(en, $"已加载 Logo：{fn}", $"Loaded logo: {fn}"), allowSvg: true, sourcePath: path);
                break;
        }
    }
}
