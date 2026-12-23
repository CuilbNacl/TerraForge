using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Merch.Core;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed class CustomLibraryWindow : Window
{
    private readonly CustomLibraryStore _store;
    private readonly bool _english;
    private readonly ListBox _factionList = new();
    private readonly ListBox _branchList = new();
    private readonly ListBox _regionList = new();
    private readonly TextBlock _msg = new() { Foreground = Brush.Parse("#9ba6b7"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private byte[]? _pendingBranchIcon;
    private string _pendingBranchExt = ".png";

    public bool Changed { get; private set; }

    public CustomLibraryWindow(CustomLibraryStore store, bool english)
    {
        _store = store;
        _english = english;
        Title = I18n.T(english, "自定义图库（便携持久化）", "Custom Library (Portable)");
        Width = 720;
        Height = 540;
        Background = Brush.Parse("#111318");

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(14) };
        var tabs = new TabControl
        {
            Items =
            {
                new TabItem { Header = I18n.T(english, "阵营 Logo", "Factions"), Content = BuildFactionsTab() },
                new TabItem { Header = I18n.T(english, "干员分支", "Branches"), Content = BuildBranchesTab() },
                new TabItem { Header = I18n.T(english, "地区 / 主题", "Regions"), Content = BuildRegionsTab() }
            }
        };
        root.Children.Add(tabs);
        Grid.SetRow(_msg, 1);
        _msg.Margin = new Thickness(4, 8, 4, 0);
        if (!string.IsNullOrWhiteSpace(store.LastError))
            _msg.Text = store.LastError;
        root.Children.Add(_msg);
        Content = root;
        RefreshLists();
    }

    private Control BuildFactionsTab()
    {
        var labelBox = new TextBox { PlaceholderText = I18n.T(_english, "阵营名称", "Faction label"), Width = 200 };
        var addBtn = new Button { Content = I18n.T(_english, "上传图片添加", "Upload & Add") };
        var delBtn = new Button { Content = I18n.T(_english, "删除选中", "Remove Selected") };
        addBtn.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = I18n.T(_english, "选择阵营 Logo 图片", "Pick Faction Logo"),
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.svg"] }]
                });
                string? path = files.FirstOrDefault()?.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path)) return;
                var bytes = await File.ReadAllBytesAsync(path);
                int w = 512, h = 512;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext != ".svg")
                {
                    using var bmp = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("Invalid image file.");
                    w = bmp.Width; h = bmp.Height;
                }
                string lbl = string.IsNullOrWhiteSpace(labelBox.Text) ? Path.GetFileNameWithoutExtension(path) : labelBox.Text;
                _store.AddFaction(lbl, bytes, w, h, ext);
                Changed = true;
                labelBox.Text = "";
                RefreshLists();
                _msg.Text = I18n.T(_english, $"已添加阵营：{lbl}", $"Added faction: {lbl}");
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        delBtn.Click += (_, _) =>
        {
            try
            {
                if (_factionList.SelectedItem is CustomFactionEntry f && _store.RemoveFaction(f.Id))
                {
                    Changed = true;
                    RefreshLists();
                }
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 8), Children = { labelBox, addBtn, delBtn } };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(row);
        Grid.SetRow(_factionList, 1);
        grid.Children.Add(_factionList);
        return grid;
    }

    private Control BuildBranchesTab()
    {
        var classBox = new ComboBox
        {
            Width = 120,
            SelectedIndex = 1,
            ItemsSource = new[] { "VANGUARD", "GUARD", "DEFENDER", "SNIPER", "CASTER", "MEDIC", "SUPPORTER", "SPECIALIST" }
        };
        var valBox = new TextBox { PlaceholderText = I18n.T(_english, "英文代码 (如 CHAIN MEDIC)", "Code (e.g. CHAIN MEDIC)"), Width = 155 };
        var lblBox = new TextBox { PlaceholderText = I18n.T(_english, "显示名", "Display label"), Width = 115 };
        var iconBtn = new Button { Content = I18n.T(_english, "图标", "Icon") };
        var addBtn = new Button { Content = I18n.T(_english, "添加分支", "Add") };
        var delBtn = new Button { Content = I18n.T(_english, "删除选中", "Remove") };
        iconBtn.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = I18n.T(_english, "选择分支图标 (PNG/SVG)", "Pick Branch Icon"),
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.svg"] }]
                });
                string? path = files.FirstOrDefault()?.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path)) return;
                _pendingBranchIcon = await File.ReadAllBytesAsync(path);
                _pendingBranchExt = Path.GetExtension(path).ToLowerInvariant();
                _msg.Text = I18n.T(_english, $"已选择图标：{Path.GetFileName(path)}", $"Selected icon: {Path.GetFileName(path)}");
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        addBtn.Click += (_, _) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(valBox.Text)) return;
                string cls = classBox.SelectedItem as string ?? "GUARD";
                _store.AddSubClass(cls, valBox.Text, lblBox.Text ?? "", _pendingBranchIcon, _pendingBranchExt);
                _pendingBranchIcon = null;
                Changed = true;
                valBox.Text = lblBox.Text = "";
                RefreshLists();
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        delBtn.Click += (_, _) =>
        {
            try
            {
                if (_branchList.SelectedItem is string s)
                {
                    var parts = s.Split(" | ");
                    if (parts.Length >= 2 && _store.RemoveSubClass(parts[0], parts[1]))
                    {
                        Changed = true;
                        RefreshLists();
                    }
                }
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 8), Children = { classBox, valBox, lblBox, iconBtn, addBtn, delBtn } };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(row);
        Grid.SetRow(_branchList, 1);
        grid.Children.Add(_branchList);
        return grid;
    }

    private Control BuildRegionsTab()
    {
        var valBox = new TextBox { PlaceholderText = I18n.T(_english, "地区值 (如 TALOS-II)", "Value (e.g. TALOS-II)"), Width = 180 };
        var lblBox = new TextBox { PlaceholderText = I18n.T(_english, "显示名", "Label"), Width = 160 };
        var addBtn = new Button { Content = I18n.T(_english, "添加地区", "Add") };
        var delBtn = new Button { Content = I18n.T(_english, "删除选中", "Remove") };
        addBtn.Click += (_, _) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(valBox.Text)) return;
                _store.AddRegion(valBox.Text, lblBox.Text ?? "");
                Changed = true;
                valBox.Text = lblBox.Text = "";
                RefreshLists();
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        delBtn.Click += (_, _) =>
        {
            try
            {
                if (_regionList.SelectedItem is CustomRegionEntry r && _store.RemoveRegion(r.Value))
                {
                    Changed = true;
                    RefreshLists();
                }
            }
            catch (Exception ex) { _msg.Text = ex.GetBaseException().Message; }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 8), Children = { valBox, lblBox, addBtn, delBtn } };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(row);
        Grid.SetRow(_regionList, 1);
        grid.Children.Add(_regionList);
        return grid;
    }

    private void RefreshLists()
    {
        _factionList.ItemsSource = _store.Data.Factions.ToList();
        _branchList.ItemsSource = _store.Data.SubClasses.SelectMany(kv => kv.Value.Select(v => $"{kv.Key} | {v.Value} | {v.Label}")).ToList();
        _regionList.ItemsSource = _store.Data.Regions.ToList();
    }
}
