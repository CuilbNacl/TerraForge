using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Merch.Core;
using Merch.Rendering;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    private sealed record CardGuides(ImmutableList<CanvasGuide> Lines, GuideOptions Options, bool Visible);
    private readonly Dictionary<string, CardGuides> _cardGuides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EditorView> _studioViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _guideManager = new() { Focusable = false };
    private readonly Button _historyButton = new() { Focusable = false };
    private readonly Button _helpButton = new() { Content = "?", Focusable = false };
    private readonly Button _projectButton = new() { Content = "工程 ▾", Focusable = false };
    private readonly List<string> _recentProjects;

    private void ManageGuides() => EditorMenus.Guides(_guideManager, _english, _guideSnapshot, _overlay.GuideOptions,
        (guides, options) =>
        {
            MarkEdited();
            _overlay.GuideOptions = options;
            if (!guides.SequenceEqual(_guideSnapshot))
            {
                _overlay.ShowRulers = true;
                RestoreGuides(guides);
                RecordComposition();
            }
            UpdateModePillsStyle();
            UpdateRulerLabelMargin();
            UpdateCardFitSize();
            SyncOverlay(force: true);
        });

    private void ShowHistory()
    {
        RecordComposition();
        string T(string zh, string en) => I18n.T(_english, zh, en);
        EditorMenus.History(_historyButton, _compositionHistory.States, _compositionHistory.Cursor, _english,
            (a,b) => a.Media != b.Media ? T("素材更改", "Media") : a.Guides != b.Guides ? T("基准线", "Guides") :
                a.Crop != b.Crop || a.Mask != b.Mask ? T("裁切与蒙版", "Crop / Mask") :
                (a.BackScale,a.BackX,a.BackY) != (b.BackScale,b.BackX,b.BackY) ? T("背面构图", "Back") :
                (a.LogoScale,a.LogoX,a.LogoY,a.BrandScale,a.BrandX,a.BrandY) != (b.LogoScale,b.LogoX,b.LogoY,b.BrandScale,b.BrandX,b.BrandY)
                    ? "Logo" : !a.Sidebar.Equals(b.Sidebar) ? T("属性调整", "Properties") : T("立绘调整", "Portrait"), i =>
            {
                if (_compositionHistory.Jump(i) is { } state) RestoreComposition(state);
            });
    }

    private void ShowKeys(Button button)
    {
        string T(string zh, string en) => I18n.T(_english, zh, en);
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 16, RowSpacing = 8 };
        void Row(string key, string zh, string en)
        {
            var i = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = new TextBlock { Text = key, FontWeight = FontWeight.SemiBold };
            var label = new TextBlock { Text = T(zh, en) };
            Grid.SetRow(k,i); Grid.SetRow(label,i); Grid.SetColumn(label,1);
            grid.Children.Add(k); grid.Children.Add(label);
        }
        Row("Tab", "画布专注模式", "Toggle focus on canvas");
        Row("F11", "纯成品预览，单击或 Esc 返回", "Clean preview, click or Esc to exit");
        Row(T("双击卡面", "Double click"), "单面编辑 / 恢复双面", "Isolate face / restore both");
        Row("Ctrl + F", "在左栏中查找参数", "Find property in sidebar");
        Row(T("右键", "Right click"), "选中对象的构图菜单", "Placement menu");
        Row("Ctrl + S / O", "保存 / 打开工程", "Save / open project");
        Row("Ctrl + Z / Y", "撤销 / 重做", "Undo / redo");
        Row("V / H / T", "移动立绘 / 抓手 / 自由变换", "Move / pan / transform");
        Row("P / A", "钢笔 / 锚点", "Pen / anchor");
        Row("Enter / Esc", "确认 / 取消当前操作", "Confirm / cancel gesture");
        Row("← ↑ ↓ →", "微移 1 px，按 Shift 移动 10 px", "Nudge 1 px, Shift for 10 px");
        Row("Ctrl", "拖动时忽略基准线及吸附", "Bypass guides and snapping");
        Row("Space", "拖动平移，也可用鼠标中键", "Pan or use middle drag");
        Row("Alt", "主画布临时切换滚轮缩放与平移", "Swap canvas wheel zoom / pan");
        Row("C", "裁切框，双击框内完成", "Crop, double-click inside to finish");
        Row(T("Shift + 右键", "Shift + right click"), "抠图工作台菜单", "Studio canvas menu");
        Row("Q", "按住对比原图", "Hold for original");
        new Flyout { Content = grid }.ShowMenuAt(button);
    }

    private async Task RefreshReferenceAsync(CutoutStudioView view, DocumentSnapshot snapshot, int revision)
    {
        try
        {
            var package = _akmtStore.TryGet(snapshot.TemplateId.Value);
            var layers = await Task.Run(() =>
            {
                using var renderer = new RenderService();
                return renderer.RenderCutoutReference(snapshot, _assets, _library, package);
            });
            if (!_closed && _activeCutoutView == view && _revision == revision) view.ReplaceReference(layers);
        }
        catch (Exception ex)
        {
            if (!_closed && _activeCutoutView == view && _revision == revision)
                SetStatus(en => I18n.T(en, $"参考图刷新失败：{ex.Message}", $"Reference refresh failed: {ex.Message}"));
        }
    }
}

internal sealed partial class CutoutStudioView
{
    private EditorView? _pendingEnvironment;
    internal EditorView EnvironmentState() => (_original?.Canvas ?? _canvas).EnvironmentState();
    internal void UseEnvironment(EditorView state)
    {
        _pendingEnvironment = state;
        _canvas.UseEnvironment(state);
    }
    internal void ReplaceReference(PreviewSandwich layers)
    {
        var under = AsImage(layers.Underlay);
        var over = AsImage(layers.Overlay);
        _canvas.ReferenceUnderlay?.Dispose();
        _canvas.ReferenceOverlay?.Dispose();
        _canvas.ReferenceUnderlay = under;
        _canvas.ReferenceOverlay = over;
        _canvas.SetReference(_canvas.ReferenceEnabled, _canvas.ReferenceOpacity);
    }
    private Button MenuButton(string label, Action<Button> action)
    {
        Button b = null!;
        b = Button(() => label, () => action(b));
        b.Focusable = false;
        return b;
    }
    private string ShapeTitle(PortraitMaskShape shape, int index) =>
        (shape.Hidden ? "○ " : "") + (shape.Locked ? "■ " : "") +
        (shape.Name ?? T($"路径 {index+1}", $"Path {index+1}")) + $" · {shape.Points.Count}";
    private void ShowPathMenu(Button button, int i, PortraitMaskShape shape)
    {
        var panel = new StackPanel { Spacing = 5, Width = 214 };
        var fly = new Flyout { Content = panel };
        var name = new TextBox { Text = shape.Name, MaxLength = 40, PlaceholderText = T("路径名称", "Path name"), IsEnabled = !shape.Locked };
        Button Item(string label, Action action, bool enabled = true)
        {
            var b = new Button { Content = label, IsEnabled = enabled };
            b.Click += (_, _) => { fly.Hide(); if (!_disposed && !IsBusy && i < _canvas.Shapes.Count && _canvas.Shapes[i] == shape) action(); };
            return b;
        }
        panel.Children.Add(name);
        panel.Children.Add(EditorMenus.Row(Item(T("命名", "Rename"), () => _canvas.ManagePath(i, shape with
            { Name = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim() }), !shape.Locked),
            Item(shape.Hidden ? T("显示", "Show") : T("隐藏", "Hide"), () => _canvas.ManagePath(i, shape with { Hidden = !shape.Hidden })),
            Item(shape.Locked ? T("解锁", "Unlock") : T("锁定", "Lock"), () => _canvas.ManagePath(i, shape with { Locked = !shape.Locked }))));
        panel.Children.Add(EditorMenus.Row(Item("↑", () => _canvas.ManagePath(i,shape,-1), i > 0 && !shape.Locked),
            Item("↓", () => _canvas.ManagePath(i,shape,1), i+1 < _canvas.Shapes.Count && !shape.Locked),
            Item(T("复制", "Copy"), () => _canvas.ManagePath(i,shape,duplicate:true)),
            Item(T("删除", "Delete"), () => _canvas.RemoveShape(i), !shape.Locked)));
        panel.Children.Add(new TextBlock { Text = T("隐藏的路径不参与导出。", "Hidden paths are excluded from export."), FontSize = UiTypography.Small });
        fly.ShowMenuAt(button);
    }
}
