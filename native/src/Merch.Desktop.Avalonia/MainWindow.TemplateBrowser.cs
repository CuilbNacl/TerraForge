using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private string StarLabel(string id) => _browse.Favorite(id) ? PT("★ 取消收藏","★ Remove favorite") : PT("☆ 收藏模板","☆ Add favorite");
    private string PillLabel(TemplateDefinition t) => (_browse.Favorite(t.Id) ? "★ " : "") +
        (t.Id.StartsWith("ext:",StringComparison.OrdinalIgnoreCase) ? "✦ " : "") + TemplateName(t);

    private void ToggleFavorite(string id)
    {
        _browse.Toggle(id);
        foreach (var (button,t) in _templatePills)
            if (t.Id == id && button.Content is TextBlock text) text.Text = PillLabel(t);
        SavePrefs();
    }

    private async Task ChooseTemplateAsync(TemplateDefinition template)
    {
        if (_closed || _selectedTemplate?.Id == template.Id || _loadingProject || LayoutBusy) return;
        if (_activeTab == PreviewTab.Cutout && !await ConfirmLeaveCutoutAsync()) return;
        if (_closed || !_templateItems.Contains(template)) return;
        _selectedTemplate = template;
        UpdateTemplatePillsStyle();
        ApplyTemplateDefaults();
        RevealTemplate(animate: true);
        SavePrefs();
    }

    // A vector chevron avoids changing fallback font metrics for the existing canvas toolbar.
    private static Control DropdownLabel(string label, IBrush brush) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children =
        {
            new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
            new global::Avalonia.Controls.Shapes.Path
            {
                Width = 7, Height = 4, VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse("M0,0 L7,0 L3.5,4 Z"), Fill = brush
            }
        }
    };

    private Button BrowseButton(string text, bool active = false)
    {
        var button = new Button { Content = text };
        StyleBrowseButton(button,active);
        return button;
    }

    private void StyleBrowseButton(Button button,bool active) => _theme.StyleBrowserFilter(button, active);

    // Reserve room for the Fluent presenter (12 DIP padding + border per side)
    // and the work-area edges. Only the middle list should need to scroll.
    private Size BrowserSpace(Control anchor)
    {
        var screen = Screens.ScreenFromVisual(anchor) ?? Screens.Primary;
        if (screen is null) return Bounds.Size;
        var area = screen.WorkingArea.ToRect(screen.Scaling);
        return new Size(Math.Max(1, area.Width - 50), Math.Max(1, area.Height - 50));
    }

    private void ShowTemplates()
    {
        if (LayoutBusy || _closed) return;
        const int pageSize = 6;
        var items = _templateItems.Select(Describe).ToArray();
        var space = BrowserSpace(_templateBar);
        var panel = new Grid { Background = _theme.Panel, RowDefinitions = new("Auto,Auto,*,Auto"), RowSpacing = 10,
            Width = Math.Min(762, space.Width), MaxHeight = space.Height };
        var title = BrowseLabel(PT("全部模板","Templates"),17,true);
        var search = _theme.PopupInput(PT("搜索名称、ID、尺寸或功能…","Name, ID, size or feature…"), Math.Min(260, panel.Width / 2));
        search.FontSize = UiTypography.Body;
        search.MaxLength = 96;
        search.HorizontalAlignment = HorizontalAlignment.Right;
        var heading = new Grid { ColumnDefinitions = new("*,Auto"), Children = { _theme.PopupHeading(title, "TPL"),search }, ColumnSpacing = _theme.IsIndustrial ? 8 : 0 };
        Grid.SetColumn(search,1);
        panel.Children.Add(heading);
        var tabs = new WrapPanel { MaxWidth = panel.Width, ItemSpacing = 5, LineSpacing = 4 };
        var category = new ComboBox { ItemsSource = new[] { PT("所有外部来源","All sources"), PT("已导入","Imported"), PT("本地目录","Local folder") },
            SelectedIndex = 0, FontSize = UiTypography.Small, MinHeight = 27, Padding = new Thickness(8,3), IsVisible = false };
        var filterRow = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { tabs,category } };
        Grid.SetRow(filterRow, 1);
        panel.Children.Add(filterRow);
        var cards = new WrapPanel { ItemSpacing = 9, LineSpacing = 9 };
        var scroll = new WheelScrollViewer { Content = cards, MaxHeight = Math.Clamp(Bounds.Height - 305,205,454),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        panel.Children.Add(scroll);
        var note = BrowseLabel(PT("原图与默认排版 · 点击卡片切换","Original art + defaults · Select a card to switch"));
        var previous = BrowseButton("‹");
        var next = BrowseButton("›");
        var count = BrowseLabel("");
        var pager = new StackPanel { Spacing = 9, Orientation = Orientation.Horizontal, Children = { previous,count,next } };
        Grid.SetColumn(pager,1);
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), Children = { note,pager } };
        Grid.SetRow(footer, 3);
        panel.Children.Add(footer);
        var fly = new Flyout { Content = panel, Placement = PlacementMode.Bottom };
        fly.FlyoutPresenterClasses.Add("tf-browser");
        int columns = panel.Width >= 720 ? 3 : panel.Width >= 490 ? 2 : 1;
        double cardWidth = Math.Floor((panel.Width - 12) / columns) - cards.ItemSpacing;
        var filter = TemplateFilter.All;
        int page = 0;
        foreach (var label in new[] { PT("全部","All"),PT("★ 收藏","★ Favorites"),PT("最近使用","Recent"),PT("内置","Built-in"),PT("外部 AKMT","External AKMT") })
        {
            var option = (TemplateFilter)tabs.Children.Count;
            var button = BrowseButton(label);
            button.Click += (_,_) => { filter = option; page = 0; Refresh(); };
            tabs.Children.Add(button);
        }
        void Refresh()
        {
            foreach (var b in tabs.Children.OfType<Button>()) StyleBrowseButton(b,tabs.Children.IndexOf(b) == (int)filter);
            category.IsVisible = filter == TemplateFilter.External;
            var matches = _browse.Filter(items,filter,search.Text);
            if (category.IsVisible && category.SelectedIndex > 0)
                matches = matches.Where(e => _akmtStore.TryGet(e.Template.Id)?.IsInstalled == (category.SelectedIndex == 1));
            var list = matches.ToArray();
            int pages = Math.Max(1,(list.Length+pageSize-1)/pageSize);
            page = Math.Clamp(page,0,pages-1);
            previous.IsEnabled = page > 0;
            next.IsEnabled = page+1 < pages;
            count.Text = $"{page+1} / {pages}";
            title.Text = PT("全部模板","Templates") + $"   {list.Length}";
            cards.Children.Clear();
            scroll.Scroll.Stop();
            scroll.Offset = default;
            if (list.Length == 0)
            {
                var empty = BrowseLabel(PT("没有匹配的模板。试试其他关键词或分类。","No matches. Try another keyword or category."),13);
                empty.Margin = new Thickness(10,36);
                cards.Children.Add(empty);
            }
            foreach (var entry in list.Skip(page*pageSize).Take(pageSize))
            {
                var template = entry.Template;
                bool active = template.Id == _selectedTemplate?.Id;
                var name = BrowseLabel(TemplateName(template),12.5,true);
                var origin = BrowseLabel((active ? PT("当前 · ","Current · ") : "") + Origin(entry));
                if (active) origin.Foreground = _theme.Accent;
                var label = new StackPanel { Spacing = 2, Children = { name,origin } };
                var star = BrowseButton(_browse.Favorite(template.Id) ? "★" : "☆");
                star.FontSize = UiTypography.Favorite;
                star.Padding = new Thickness(6,1);
                star.Foreground = _browse.Favorite(template.Id) ? _theme.Accent : _theme.Muted;
                ToolTip.SetTip(star,StarLabel(template.Id));
                star.Click += (_,_) => { ToggleFavorite(template.Id); Refresh(); };
                var top = new Grid { ColumnDefinitions = new("*,Auto"), Children = { label,star } };
                Grid.SetColumn(star,1);
                var content = new StackPanel { Spacing = 4, Children = { top, StyleFrame(entry,false),
                    BrowseLabel(entry.Pixels),BrowseLabel(Specifications(entry)) } };
                var card = new Border { Width = Math.Max(1, cardWidth),
                    Padding = new Thickness(9), Background = active ? _theme.AccentTint : _theme.PanelAlt,
                    BorderBrush = active ? _theme.Accent : _theme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = _theme.FrameRadius(UiMetrics.Selector), Tag = template, Child = content, Cursor = new Cursor(StandardCursorType.Hand) };
                if (_theme.IsIndustrial && active)
                {
                    card.BorderThickness = new Thickness(3, 1, 1, 1);
                    card.Padding = new Thickness(7, 9, 9, 9);
                }
                ToolTip.SetTip(label,TemplateName(template) + Environment.NewLine + template.Id);
                card.PointerEntered += (_,_) => card.BorderBrush = _theme.Accent;
                card.PointerExited += (_,_) => card.BorderBrush = active ? _theme.Accent : _theme.Border;
                card.Tapped += async (_,e) =>
                {
                    if (e.Source is Visual source && (source == star || star.IsVisualAncestorOf(source))) return;
                    e.Handled = true;
                    fly.Hide();
                    await ChooseTemplateAsync(template);
                };
                cards.Children.Add(card);
            }
        }
        search.TextChanging += (_,_) => { page = 0; Refresh(); };
        search.KeyDown += async (_,e) =>
        {
            if (e.Key != Key.Enter || cards.Children.FirstOrDefault() is not Border first || first.Tag is not TemplateDefinition target) return;
            e.Handled = true;
            fly.Hide();
            await ChooseTemplateAsync(target);
        };
        category.SelectionChanged += (_,_) => { page = 0; Refresh(); };
        previous.Click += (_,_) => { page--; Refresh(); };
        next.Click += (_,_) => { page++; Refresh(); };
        Refresh();
        fly.ShowMenuAt(_templateBar);
        search.Focus();
    }
}
