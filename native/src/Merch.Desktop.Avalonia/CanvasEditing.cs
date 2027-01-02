using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal sealed record GuideOptions(bool Locked = false, bool Hidden = false);
internal sealed record EditorView(CutoutTool Tool, CutoutPreview Preview, bool Rulers, GuideOptions Options,
    ImmutableList<CanvasGuide> Guides, bool Reference, float Opacity, string Backdrop);

internal static class EditorMenus
{
    public static void Zoom(Button button, bool english, double scale, int min, int max, Action<double> apply)
    {
        var panel = new StackPanel { Spacing = 6 };
        var fly = new Flyout { Content = panel };
        var input = new TextBox { Text = (scale * 100).ToString("0.##", CultureInfo.InvariantCulture), MaxLength = 7 };
        var ok = new Button { Content = I18n.T(english, "缩放 %", "Zoom %") };
        void ZoomTo(double percent) { fly.Hide(); apply(percent / 100); }
        void Submit()
        {
            if (double.TryParse(input.Text?.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && value >= min && value <= max) ZoomTo(value);
            else { input.Focus(); input.SelectAll(); }
        }
        ok.Click += (_, _) => Submit();
        input.KeyDown += (_, e) => { if (e.Key == global::Avalonia.Input.Key.Enter) { e.Handled = true; Submit(); } };
        var presets = new WrapPanel { ItemSpacing = 5 };
        foreach (int percent in new[] { 50, 100, 200, 400 })
        {
            var preset = new Button { Content = percent + "%" };
            preset.Click += (_, _) => ZoomTo(percent);
            presets.Children.Add(preset);
        }
        panel.Children.Add(presets);
        panel.Children.Add(Row(input, ok));
        panel.Children.Add(new TextBlock { Text = $"{min}% – {max}%" });
        fly.ShowMenuAt(button);
        input.Focus();
        input.SelectAll();
    }

    public static void Guides(Button button, bool english, ImmutableList<CanvasGuide> guides, GuideOptions options,
        Action<ImmutableList<CanvasGuide>, GuideOptions> set)
    {
        string T(string a, string b) => I18n.T(english, a, b);
        var panel = new StackPanel { Width = 244, Spacing = 5 };
        var fly = new Flyout { Content = panel };
        var locked = new CheckBox { Content = T("锁定基准线", "Lock guides"), IsChecked = options.Locked };
        var hidden = new CheckBox { Content = T("隐藏基准线，保留标尺", "Hide guides, keep rulers"), IsChecked = options.Hidden };
        panel.Children.Add(locked);
        panel.Children.Add(hidden);
        var list = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { T("新增基准线", "New guide") }
            .Concat(guides.Select(g => $"{(g.Vertical ? "X" : "Y")}  {g.Position:0.###} px")).ToArray(), SelectedIndex = 0 };
        var axis = new ComboBox { ItemsSource = new[] { T("垂直 X", "Vertical X"), T("水平 Y", "Horizontal Y") }, SelectedIndex = 0 };
        var value = new TextBox { Text = "0", PlaceholderText = "px", Width = 106 };
        var apply = new Button { Content = T("确定", "Apply") };
        var remove = new Button { Content = T("删除", "Delete") };
        void Update()
        {
            options = new(locked.IsChecked == true, hidden.IsChecked == true);
            remove.IsEnabled = !options.Locked && list.SelectedIndex > 0;
            apply.IsEnabled = !options.Locked && double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double pos)
                && double.IsFinite(pos) && Math.Abs(pos) <= 1000000;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex > 0)
            {
                var g = guides[list.SelectedIndex - 1];
                axis.SelectedIndex = g.Vertical ? 0 : 1;
                value.Text = g.Position.ToString("0.###", CultureInfo.InvariantCulture);
            }
            Update();
        };
        locked.IsCheckedChanged += (_, _) => { Update(); set(guides, options); };
        hidden.IsCheckedChanged += (_, _) => { Update(); set(guides, options); };
        value.TextChanged += (_, _) => Update();
        apply.Click += (_, _) =>
        {
            Update();
            if (!apply.IsEnabled) return;
            var guide = new CanvasGuide(axis.SelectedIndex == 0, double.Parse(value.Text!, CultureInfo.InvariantCulture));
            set(list.SelectedIndex > 0 ? guides.SetItem(list.SelectedIndex - 1, guide) : guides.Add(guide), options);
            fly.Hide();
        };
        remove.Click += (_, _) => { set(guides.RemoveAt(list.SelectedIndex - 1), options); fly.Hide(); };
        panel.Children.Add(list);
        panel.Children.Add(Row(axis, value));
        panel.Children.Add(Row(apply, remove));
        panel.Children.Add(new TextBlock { Text = T("Ctrl 拖动可忽略基准线", "Ctrl + drag ignores guides"), FontSize = UiTypography.Small });
        Update();
        fly.ShowMenuAt(button);
    }

    public static WrapPanel Row(params Control[] items)
    {
        var row = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
        foreach (var c in items) row.Children.Add(c);
        return row;
    }

    public static void History<T>(Button button, IReadOnlyList<T> states, int cursor, bool english,
        Func<T,T,string> describe, Action<int> go)
    {
        var panel = new StackPanel { Spacing = 3, Width = 216 };
        var fly = new Flyout { Content = new WheelScrollViewer { Content = panel, MaxHeight = 340 } };
        for (int i = states.Count - 1; i >= 0; i--)
        {
            int index = i;
            var label = i == 0 ? I18n.T(english,"起始状态", "Initial state") : describe(states[i-1], states[i]);
            var item = new Button { Content = $"{(i == cursor ? "▶" : "  ")} {i}   {label}", HorizontalAlignment = HorizontalAlignment.Stretch };
            item.Click += (_, _) => { fly.Hide(); go(index); };
            panel.Children.Add(item);
        }
        fly.ShowMenuAt(button);
    }
}

internal sealed partial class CutoutCanvasControl
{
    public GuideOptions GuideOptions { get; private set; } = new();
    public string Backdrop { get; private set; } = "";
    public void SetBackdrop(string value) { Backdrop = value; InvalidateVisual(); Changed?.Invoke(); }
    // Inspection modes are transient, so saved projects retain the last editing view.
    public EditorView EnvironmentState() => new(Tool, Inspecting ? _editingPreview : Preview, ShowRulers, GuideOptions, _guides, ReferenceEnabled, ReferenceOpacity, Backdrop);
    public void UseEnvironment(EditorView view)
    {
        ShowRulers = view.Rulers;
        GuideOptions = view.Options;
        _guides = view.Guides;
        Backdrop = view.Backdrop;
        Preview = view.Preview;
        ReferenceEnabled = view.Reference;
        ReferenceOpacity = view.Opacity;
        Tool = view.Tool;
        UpdateCursor();
        Repaint();
        Changed?.Invoke();
    }
    public void ManageGuides(Button button, bool english) => EditorMenus.Guides(button, english, _guides, GuideOptions, (next, options) =>
    {
        if (!_guides.SequenceEqual(next)) { FinishTransform(true); Push(); _guides = next; ShowRulers = true; }
        GuideOptions = options;
        InvalidateVisual();
        Changed?.Invoke();
    });
    private bool Editable(int i) => i >= 0 && i < Shapes.Count && !Shapes[i].Hidden && !Shapes[i].Locked;
    private bool CanEditSelection => Tool is CutoutTool.Pen or CutoutTool.Select &&
        (_active < 0 ? _selectedAnchor < _draft.Count : Editable(_active) && (Tool == CutoutTool.Select || _alt));
    private bool PriorityTarget(Point point)
    {
        if (IsTransforming && Handles.Any(h => Distance(point, BoxPoint(SourceRect, h)) <= 8 / CamScale)) return true;
        if (!EditingPoints) return Tool == CutoutTool.Pen && (LastHandleAt(point) != null ||
            CanClose && Distance(point, new(_draft[0].X, _draft[0].Y)) <= 14 / CamScale);
        if (HitPoints(_draft, point) != null) return true;
        for (int i = 0; i < Shapes.Count; i++)
            if (Editable(i) && HitPoints(Shapes[i].Points, point, i == _active) != null) return true;
        return false;
    }
    public void ManagePath(int index, PortraitMaskShape next, int offset = 0, bool duplicate = false)
    {
        if (index < 0 || index >= Shapes.Count || index + offset < 0 || index + offset >= Shapes.Count) return;
        FinishTransform(true);
        Push();
        if (duplicate) { index++; Shapes.Insert(index, next with { Locked = false }); }
        else { Shapes.RemoveAt(index); index += offset; Shapes.Insert(index, next); }
        _active = Editable(index) ? index : -1;
        _selectedAnchor = -1;
        MaskChanged();
    }
    public void History(Button button, bool english)
    {
        FinishTransform(true);
        string T(string zh, string en) => I18n.T(english, zh, en);
        EditorMenus.History(button, _history.States(Capture()), _history.Cursor, english, (a,b) =>
            a.Crop != b.Crop ? T("裁切", "Crop") : a.Transform != b.Transform ? T("立绘构图", "Placement") :
            a.Guides != b.Guides ? T("基准线", "Guide") : a.Draft != b.Draft ? T("钢笔锚点", "Pen point") :
            a.Feather != b.Feather ? T("羽化", "Feather") : T("蒙版与路径", "Mask / path"),
            i => { while (_history.Cursor > i) Undo(); while (_history.Cursor < i && CanRedo) Redo(); });
    }
}
