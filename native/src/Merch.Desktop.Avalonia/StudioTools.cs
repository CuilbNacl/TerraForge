using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

internal sealed partial class CutoutStudioView
{
    private bool _showHints = true, _showMap = true;
    private Border? _mapHost;
    private bool SpecialTool => _canvas.IsCropping || _canvas.IsTransforming || _canvas.Inspecting;
    private bool PathTool => !SpecialTool && _canvas.Tool is CutoutTool.Select or CutoutTool.Pen;

    private string ToolHint(CutoutTool tool) => tool switch
    {
        CutoutTool.Pen => T("拖出手柄 · Shift 吸附 · Ctrl 移点 · Alt 调单柄或点末端收柄 · 右键退点 · Enter 闭合",
            "Drag for curve · Shift snap · Ctrl move · Alt split or click end to retract · Right-click back · Enter close"),
        CutoutTool.Select => T("拖动锚点或手柄 · 方向键微移 · 双击切换平滑 · Delete 删除",
            "Drag points or handles · Arrows nudge · Double-click to smooth · Delete removes"),
        CutoutTool.Move => T("拖动立绘 · 方向键微移 · Ctrl 暂停吸附 · 空格或中键平移",
            "Drag portrait · Arrows nudge · Ctrl bypasses snapping · Space or middle drag pans"),
        _ => T("拖动平移 · Alt + 滚轮缩放 · 右键打开画布菜单", "Drag to pan · Alt + wheel zooms · Right-click for menu")
    };

    private string CurrentHint() => _canvas.IsCropping
        ? T("拖动边框裁切 · Esc 取消拖动 · 双击框内或 Enter 完成","Drag edges · Esc cancels drag · Double-click inside or Enter to finish")
        : _canvas.IsTransforming ? T("拖动变换 · Alt 居中 · Enter 确定 · Esc 取消", "Transform · Alt centers · Enter confirms · Esc cancels")
        : _canvas.Preview == CutoutPreview.Split ? T("原图  ←  拖动分界线  →  人物层 · Esc 返回","Original  ←  Drag divider  →  Character · Esc exits")
        : _canvas.Preview == CutoutPreview.Mask ? T("白色保留 · 黑色移除 · 灰色半透明 · Esc 返回","White keeps · Black removes · Gray blends · Esc exits")
        : ToolHint(_canvas.Tool);

    private void InstallMap()
    {
        var map = new CutoutCanvasControl.StudioMap(_canvas);
        _mapHost = new Border { Child = map, BorderBrush = _theme.Border, BorderThickness = new(1),
            Background = _theme.Panel, CornerRadius = _theme.FrameRadius(UiMetrics.Toolbar), ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0,26,12,0), IsVisible = false };
        ToolTip.SetTip(map,T("单击或拖动定位 · 在视图菜单关闭","Click or drag to pan · Hide from View"));
        _stage.Children.Add(_mapHost);
    }

    private void ShowStudioOptions(Button button)
    {
        var panel = new StackPanel { Spacing = 4 };
        var fly = new Flyout { Content = panel };
        if (_theme.IsIndustrial) panel.Children.Add(_theme.PopupHeading(new TextBlock { Text = T("抠图视图", "Cutout view") }, "MASK"));
        void Option(string title,bool value,Action<bool> toggle)
        {
            var check = new CheckBox { Content = title, IsChecked = value };
            check.IsCheckedChanged += (_,_) => { toggle(check.IsChecked == true); Refresh(); };
            panel.Children.Add(check);
        }
        Option(T("底部工具提示","Tool hints"),_showHints,v=>_showHints=v);
        Option(T("放大时显示导航器","Navigator when zoomed"),_showMap,v=>_showMap=v);
        panel.Children.Add(Label(T("Shift + 右键打开画布菜单","Shift + right-click for menu"),true));
        fly.ShowMenuAt(button);
    }

    private void ShowCanvasMenu()
    {
        var c = _canvas;
        if (IsBusy || _disposed || c.EditingGesture) return;
        var menu = new ContextMenu();
        void Add(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_,_) =>
            {
                if (!_disposed && !IsBusy && c == _canvas && !c.EditingGesture) action();
            };
            menu.Items.Add(item);
        }
        if (c.IsCropping)
        {
            Add(T("完成裁切    Enter","Finish crop    Enter"),c.ToggleCropFrame);
            Add(T("精确裁切…","Precise crop…"),async () => await TrimAsync());
            Add(T("恢复完整范围","Reset crop"),ResetCrop,c.Crop != null);
        }
        else if (c.IsTransforming)
        {
            Add(T("确定变换    Enter","Apply transform    Enter"),()=>c.FinishTransform(true));
            Add(T("取消变换    Esc","Cancel transform    Esc"),()=>c.FinishTransform(false));
        }
        else
        {
            if (c.HasDraft)
            {
                Add(T("闭合路径    Enter","Close path    Enter"),c.ClosePath,c.CanClose);
                Add(T("放弃未闭合路径","Discard open path"),c.DiscardDraft);
            }
            if (c.ActiveShape >= 0) Add(T("定位当前路径","Zoom to active path"),()=>c.Locate(c.ActiveShape));
            Add(T("自由变换    T","Free transform    T"),c.ToggleTransform);
            Add(T("裁切    C","Crop    C"),c.ToggleCropFrame);
            Add(T("黑白蒙版","Mask"),()=>c.SetPreview(CutoutPreview.Mask));
            Add(T("滑动对比","Compare"),()=>c.SetPreview(CutoutPreview.Split));
            Add(T("人物层","Character"),()=>c.SetPreview(CutoutPreview.Cutout));
        }
        Add(T("适应画布","Fit canvas"),c.FitViewport);
        Add(T("撤销    Ctrl+Z","Undo    Ctrl+Z"),c.Undo,c.CanUndo);
        Add(T("重做    Ctrl+Y","Redo    Ctrl+Y"),c.Redo,c.CanRedo);
        Add(_showHints ? T("隐藏底部提示","Hide hints") : T("显示底部提示","Show hints"),()=>{ _showHints=!_showHints; Refresh(); });
        menu.Open(c);
    }

    private void ResetCrop()
    {
        _canvas.SetCropRatio(0);
        _canvas.SetCrop(null);
        Refresh();
    }

    private Control CropTools()
    {
        var crop = Button(()=>_canvas.IsCropping ? T("完成裁切 (C)","Done (C)") : T("裁切 (C)","Crop (C)"),
            _canvas.ToggleCropFrame,HasSource,selected:()=>_canvas.IsCropping);
        ToolTip.SetTip(crop,T("C · 框选、比例和精确裁切，双击框内完成。保留原图，可撤销。",
            "C · Drag, set ratio or enter margins. Double-click to finish. Undo keeps the source."));
        var panel = new WrapPanel { Children = { crop } };
        string[] labels = [T("自由比例","Free"),T("原图比例","Original"),"1:1","3:4","4:3","2:3","3:2","9:16","16:9"];
        double[] Ratios() => [0, (double)_canvas.NaturalWidth / Math.Max(1,_canvas.NaturalHeight), 1, .75, 4d/3, 2d/3, 1.5, 9d/16, 16d/9];
        var ratio = new ComboBox { ItemsSource = labels, MinHeight = 25, Height = 27, Width = 102, FontSize = UiTypography.Small,
            Padding = new Thickness(6,2), VerticalAlignment = VerticalAlignment.Center };
        ratio.SelectionChanged += (_,_) =>
        {
            if (!_sync && ratio.SelectedIndex >= 0 && _canvas.IsCropping)
            {
                _canvas.SetCropRatio(Ratios()[ratio.SelectedIndex]);
                Refresh();
            }
        };
        _refresh.Add(() =>
        {
            ratio.IsVisible = _canvas.IsCropping;
            ratio.IsEnabled = !IsBusy;
            var values = Ratios();
            if (ratio.SelectedIndex < 0 || values[ratio.SelectedIndex] != _canvas.CropRatio)
                ratio.SelectedIndex = Array.IndexOf(values,_canvas.CropRatio);
        });
        panel.Children.Add(ratio);
        panel.Children.Add(Button(()=>T("精确裁切…","Margins…"),async()=>await TrimAsync(),HasSource,visible:()=>_canvas.IsCropping));
        panel.Children.Add(Button(()=>T("恢复完整范围","Reset crop"),ResetCrop,visible:()=>_canvas.Crop != null));
        return panel;
    }

    private Control TrialImages()
    {
        var panel = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 6 };
        void Slot(int column,string text,Func<CutoutCanvasControl?> source,Func<string?> file)
        {
            var image = new Image { Height = 50, Stretch = Stretch.Uniform };
            var label = Label(text,true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = new Border { Padding = new Thickness(4), Background = _theme.InputBg, CornerRadius = _theme.FrameRadius(UiMetrics.Tile),
                Child = new StackPanel { Children = { image,label } } };
            Grid.SetColumn(tile,column);
            panel.Children.Add(tile);
            _refresh.Add(() =>
            {
                panel.IsVisible = _original != null;
                image.Source = panel.IsVisible ? source()?.Miniature() : null;
                ToolTip.SetTip(tile,file());
            });
        }
        Slot(0,T("原草稿","Original"),()=>_original?.Canvas,()=>_original?.Name);
        Slot(1,T("试用图","Trial"),()=>_canvas,()=>_fileName);
        return panel;
    }
}
