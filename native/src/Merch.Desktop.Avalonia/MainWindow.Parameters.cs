using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private readonly Dictionary<Control, TextBlock> _fieldLabels = [];
    private readonly List<(Button Reset, Button More)> _groupActions = [];
    private readonly Button _findProperty = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private Dictionary<Control, object?>? _copiedGroup;
    private (Control Target, object? Value)? _copiedField;

    private void RegisterField(TextBlock label, Control target)
    {
        _fieldLabels[target] = label;
        label.Background = Brushes.Transparent;
        label.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(label).Properties.IsRightButtonPressed || LayoutBusy) return;
            FocusManager?.Focus(null);
            ShowParameterMenu(label, target);
            e.Handled = true;
        };
    }

    // A collapsed section still participates, but template-specific hidden controls do not.
    private Group? SectionOf(Control target, bool search = false)
    {
        if (target == _solidColor) return Group.Colors;
        for (Control? c = target; c != null; c = c.Parent as Control)
        {
            if (c == _advancedExpander.Content) return _advancedCard.IsVisible ? Group.Advanced : null;
            foreach (var (section, item) in _groups)
                if (c == item.Body) return section;
            if (!c.IsVisible && (c != _alphaParamsBox || search)) return null;
        }
        return null;
    }

    private IEnumerable<Control> GroupFields(Group group) => _factory.Keys.Where(c => SectionOf(c) == group);

    private void ApplyParameters(IEnumerable<KeyValuePair<Control, object?>> changes)
    {
        if (_activeTab != PreviewTab.Cards || _proof.IsVisible || LayoutBusy || _suppressSchedule) return;
        FocusManager?.Focus(null);
        var fields = changes.ToDictionary();
        if (fields.Count == 0) return;
        RecordComposition();
        var before = CaptureComposition();
        _suppressSchedule = true;
        try
        {
            foreach (var (control, value) in fields) WriteParameter(control, value);
            if (fields.ContainsKey(_barcodeCustom) && !fields.ContainsKey(_barcodeSync)) _barcodeSync.IsChecked = false;
            if (fields.ContainsKey(_pass1BarcodeColor) && !fields.ContainsKey(_pass1BarcodeSyncTheme)) _pass1BarcodeSyncTheme.IsChecked = false;
            if (_barcodeSync.IsChecked == true && (fields.ContainsKey(_name) || fields.ContainsKey(_barcodeSync)))
                _barcodeCustom.Text = _name.Text;
            if (_pass1BarcodeSyncTheme.IsChecked == true && !fields.ContainsKey(_pass1BarcodeColor) &&
                (fields.ContainsKey(_color) || fields.ContainsKey(_pass1BarcodeSyncTheme)))
                _pass1BarcodeColor.Text = _color.Text;
        }
        finally { _suppressSchedule = false; }
        if (before == CaptureComposition()) return;
        UpdateFlipButtonsStyle();
        UpdateBinaryPillsStyle();
        UpdatePortraitLabels();
        QueuePreferences();
        Schedule();
    }

    private void ResetField(Control field)
    {
        if (_factory.TryGetValue(field, out var value)) ApplyParameters([new(field, value)]);
    }
    private void ResetGroup(Group group) => ApplyParameters(GroupFields(group).ToDictionary(c => c, c => _factory[c]));
    private void CopyGroup(Group group)
    {
        _copiedGroup = GroupFields(group).ToDictionary(c => c, ReadParameter);
        SetStatus(en => I18n.T(en, $"已复制 {_copiedGroup.Count} 项参数，未复制素材。", $"Copied {_copiedGroup.Count} parameters without assets."));
    }
    private bool Compatible(Control target, object? value)
    {
        if (!_customLogoMedia.IsEmpty) return true;
        if (target == _logoMode && value is 1) return false;
        return (target != _brandSelect && target != _factionSelect) || value is not "custom";
    }
    private Dictionary<Control, object?> Pasteable(Group group) => _copiedGroup == null ? [] :
        GroupFields(group).Where(c => _copiedGroup.TryGetValue(c, out var v) && Compatible(c, v))
            .ToDictionary(c => c, c => _copiedGroup[c]);

    private string FieldKind(Control field)
    {
        if (_colorControls.Any(x => x.Box == field)) return "color";
        if (field is TextBox text && _offsets.ContainsKey(text)) return field == _logoRot ? "degrees" : "offset";
        if (field is Slider s && _numbers.Values.FirstOrDefault(item => item.Slider == s) is { } n)
            return n.Factor == 100 ? (s.Minimum == 0 ? "opacity" : "scale") : n.Whole ? "level" : s == _portraitRotSlider ? "degrees" : s == _alphaGamma ? "gamma" : "ratio";
        return field is TextBox ? "text" : "exact";
    }

    private bool CanPasteField(Control target) => _copiedField is { } p && Compatible(target, p.Value) &&
        (p.Target == target || FieldKind(target) != "exact" && FieldKind(p.Target) == FieldKind(target) && p.Target.GetType() == target.GetType());

    private void ShowParameterMenu(Control owner, Control? field, Group? group = null)
    {
        var menu = new ContextMenu();
        var template = _selectedTemplate;
        void Add(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => { if (template == _selectedTemplate && !LayoutBusy) action(); };
            menu.Items.Add(item);
        }
        bool canEdit = _activeTab == PreviewTab.Cards;
        if (group is { } section)
        {
            Add(PT("复制本组参数", "Copy section"), () => CopyGroup(section));
            int count = Pasteable(section).Count;
            Add(PT($"粘贴兼容参数（{count} 项）", $"Paste matching fields ({count})"), () => ApplyParameters(Pasteable(section)), canEdit && count > 0);
            Add(PT("重置本组参数", "Reset section"), () => ResetGroup(section), canEdit);
        }
        else if (field != null)
        {
            Add(PT("复制参数", "Copy value"), () => _copiedField = (field, ReadParameter(field)));
            Add(PT("粘贴参数", "Paste value"), () => ApplyParameters([new(field, _copiedField!.Value.Value)]), canEdit && CanPasteField(field));
            Add(PT("恢复默认值", "Reset value"), () => ResetField(field), canEdit);
        }
        menu.Open(owner);
    }

    private Control SectionActions(Group section)
    {
        var reset = new Button { Content = "↺", Width = 25, Height = 23 };
        var more = new Button { Content = "⋯", Width = 25, Height = 23 };
        reset.Click += (_, _) => ResetGroup(section);
        more.Click += (_, _) => ShowParameterMenu(more, null, section);
        _groupActions.Add((reset, more));
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { reset, more } };
    }

    private Control SidebarContent()
    {
        RegisterField(_signatureLabel, _signature);
        RegisterField(_barcodeLabel, _barcodeCustom);
        _findProperty.Click += (_, _) => ShowPropertySearch();
        _findProperty.Margin = new Thickness(14, 10, 18, 0);
        Grid.SetRow(_sidebarScroll, 1);
        return new Grid { RowDefinitions = new("Auto,*"), Children = { _findProperty, _sidebarScroll } };
    }

    private void StyleParameters()
    {
        _theme.CommandLabel(_findProperty, PT("查找参数…    Ctrl+F", "Find a property…    Ctrl+F"), WorkbenchIcon.Search);
        _theme.StyleFind(_findProperty);
        _findProperty.HorizontalContentAlignment = HorizontalAlignment.Left;
        foreach (var (reset, more) in _groupActions)
        {
            foreach (var b in new[] { reset, more }) _theme.StyleGroupAction(b);
            ToolTip.SetTip(reset, PT("重置本组参数，保留素材、蒙版和裁切，可撤销", "Reset parameters only. Keeps images, masks and crops. Undo available."));
            ToolTip.SetTip(more, PT("复制或粘贴本组兼容参数", "Copy or paste matching fields"));
        }
        foreach (var (control, label) in _fieldLabels)
        {
            bool numeric = control is Slider || control is TextBox box && _offsets.ContainsKey(box);
            string tip = numeric ? PT("左右拖动调整 · 双击重置 · 右键复制或粘贴", "Drag to adjust · Double-click to reset · Right-click for actions")
                : PT("右键复制、粘贴或恢复默认值", "Right-click to copy, paste or reset");
            ToolTip.SetTip(label, label.Text + Environment.NewLine + tip);
        }
        foreach (var n in _numbers.Values) ToolTip.SetTip(n.Box,
            PT("支持算式 · 回车确认 · Esc 取消 · 聚焦后滚轮或 ↑↓ 调整 · Shift 粗调 · Alt 精调",
               "Arithmetic · Enter to apply · Esc to cancel · Wheel or ↑↓ while focused · Shift coarse · Alt fine"));
    }

    private void RevealField(Control field)
    {
        if (SectionOf(field, true) is not { } section) return;
        _sidebarScroll.Scroll.Stop();
        if (section == Group.Advanced) _advancedExpander.IsExpanded = true;
        else if (!_groups[section].Body.IsVisible)
            _groups[section].Button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || !field.IsEffectivelyVisible) return;
            var label = _fieldLabels.GetValueOrDefault(field);
            var focus = _numbers.Values.FirstOrDefault(x => x.Target == field)?.Box as Control
                ?? _binaryPills.FirstOrDefault(x => x.PillWrap == field).WhiteBtn as Control ?? field;
            focus.Focus();
            if (focus is TextBox box) box.SelectAll();
            (label?.Parent as Control ?? field).BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void ShowPropertySearch()
    {
        if (LayoutBusy || !_sidebarPanel.IsVisible) return;
        var input = new TextBox { PlaceholderText = PT("输入参数名，如缩放、Logo", "Search scale, logo…") };
        var list = new WheelListBox { MaxHeight = 300 };
        var fly = new Flyout { Content = new StackPanel { Width = 256, Spacing = 6, Children = { input, list } } };
        var results = new List<Control>();
        void Refresh()
        {
            results.Clear();
            string query = input.Text?.Trim() ?? "";
            var matches = new List<(Control Field, string Text, Group Section, bool Exact)>();
            foreach (var field in _factory.Keys)
            {
                if (SectionOf(field, true) is not { } section) continue;
                var label = _fieldLabels.GetValueOrDefault(field);
                string? name = label?.Text ?? (field as CheckBox)?.Content as string;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var localized = _labels.FirstOrDefault(l => l.Label == label).Text;
                var prefix = section == Group.Advanced ? _advancedExpander.Header : _sectionTitles[(int)section].Title.Text;
                string text = $"{prefix}  ·  {name}";
                string? alias = localized?.Invoke(!_english);
                if (!$"{text} {alias}".Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                bool exact = name.Equals(query, StringComparison.OrdinalIgnoreCase) || string.Equals(alias, query, StringComparison.OrdinalIgnoreCase);
                matches.Add((field, text, section, exact));
            }
            var labels = new List<string>();
            foreach (var match in matches.OrderByDescending(m => m.Exact).ThenBy(m => m.Section))
            {
                labels.Add(match.Text);
                results.Add(match.Field);
            }
            if (labels.Count == 0) labels.Add(PT("此模板没有匹配的参数", "No matching properties"));
            list.StopScroll();
            list.ItemsSource = labels;
            list.SelectedIndex = results.Count > 0 ? 0 : -1;
        }
        void Go()
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= results.Count) return;
            fly.Hide();
            RevealField(results[index]);
        }
        input.TextChanging += (_, _) => Refresh();
        input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) Go();
            else if (e.Key is Key.Up or Key.Down && results.Count > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, results.Count - 1);
                list.ScrollIntoView(list.SelectedIndex);
            }
            else return;
            e.Handled = true;
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        list.Tapped += (_, _) => Go();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Go(); e.Handled = true; } };
        Refresh();
        fly.ShowMenuAt(_findProperty);
        input.Focus();
    }
}
