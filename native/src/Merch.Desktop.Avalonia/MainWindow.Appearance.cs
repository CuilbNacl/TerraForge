using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private Styles? _appearanceStyles;

    private void SetAppearance(bool industrial, bool light)
    {
        if (LayoutBusy || (_theme.IsIndustrial == industrial && _theme.IsLight == light)) return;
        _theme = WindowTheme(light, industrial);
        ApplyTheme();
        // Refresh only theme-dependent content. Reloading language also rebuilds template
        // choices, the cutout inspector and brand lists, unrelated to an appearance switch.
        RefreshAppearanceButton();
        foreach (var (button, template) in _templatePills)
            RefreshStyleTip(button, template);
        _allTemplates.Content = DropdownLabel(PT("全部模板", "Templates"), _theme.Accent);
        ApplyCanvasView();
        StyleParameters();
        StylePalette();
        RefreshProjectState();
        RefreshActivity();
        UpdatePortraitLabels();
        SavePrefs();
    }

    private void RefreshSectionTitles()
    {
        for (int i = 0; i < _sectionTitles.Count; i++)
        {
            var (title, text) = _sectionTitles[i];
            title.Text = (_theme.IsIndustrial, (Group)i) switch
            {
                (true, Group.Colors) => PT("主题配色", "Theme Colors"),
                (true, Group.Text) => PT("文字内容", "Text Content"),
                _ => text(_english)
            };
        }
    }

    private void RefreshAppearanceButton()
    {
        _themeBtn.Content = _theme.IsLight ? PT("暗色", "Dark") : PT("亮色", "Light");
        var hint = PT("单击切换明暗，右击选择外观。也可从工作区菜单选择。",
            "Click to toggle light/dark. Right-click or use Workspace to choose an appearance.");
        ToolTip.SetTip(_themeBtn, hint);
        AutomationProperties.SetHelpText(_themeBtn, hint);
    }

    private void ShowAppearanceMenu(Button anchor)
    {
        if (LayoutBusy) return;
        var panel = new StackPanel { Spacing = 3, MinWidth = 240 };
        var menu = new Flyout { Content = panel };
        if (_theme.IsIndustrial) panel.Children.Add(_theme.PopupHeading(new TextBlock { Text = PT("外观", "Appearance") }, "UI"));
        void Option(string name, bool industrial, bool light)
        {
            bool current = industrial == _theme.IsIndustrial && light == _theme.IsLight;
            var sample = new UiTheme(light, industrial);
            var row = new Grid { ColumnDefinitions = new("40,*,22"), ColumnSpacing = 9 };
            var swatch = new Border { Height = 22, Background = sample.Panel, BorderBrush = sample.Border,
                BorderThickness = new(1), CornerRadius = new(2), Padding = new(4),
                Child = new Border { Width = 10, Background = sample.Signal, HorizontalAlignment = HorizontalAlignment.Left } };
            var title = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            var mark = new TextBlock { Text = current ? "✓" : "", FontWeight = FontWeight.Bold,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetColumn(title, 1);
            Grid.SetColumn(mark, 2);
            row.Children.Add(swatch);
            row.Children.Add(title);
            row.Children.Add(mark);
            var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch };
            _theme.StyleBrowserFilter(button, current);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(button, current ? name + PT("（当前）", " (current)") : name);
            button.Click += (_, _) => { menu.Hide(); SetAppearance(industrial, light); };
            panel.Children.Add(button);
        }
        Option(PT("经典 · 浅色", "Classic · Light"), false, true);
        Option(PT("经典 · 深色", "Classic · Dark"), false, false);
        panel.Children.Add(new Separator());
        Option(PT("终末地 · 工业浅灰", "Endfield · Light concrete"), true, true);
        Option(PT("终末地 · 工业深炭", "Endfield · Dark charcoal"), true, false);
        menu.ShowMenuAt(anchor);
    }
}
