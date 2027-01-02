using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Merch.Core;
using Icon = Avalonia.Controls.Shapes.Path;

namespace Merch.Desktop.Avalonia;

internal sealed partial class CutoutStudioView
{
    private void RefreshShapeRows()
    {
        if (_shownShapes.SequenceEqual(_canvas.Shapes) && _shapeRows.Children.Count == _canvas.Shapes.Count)
        {
            if (_shownActive != _canvas.ActiveShape) MarkSelection();
            return;
        }
        _canvas.Highlight(-1);
        _shownShapes = _canvas.Shapes.ToArray();
        _shapeRows.Children.Clear();
        for (int i=0; i<_shownShapes.Length; i++) _shapeRows.Children.Add(PathRow(i,_shownShapes[i]));
        MarkSelection();

        void MarkSelection()
        {
            _shownActive = _canvas.ActiveShape;
            for (int i=0;i<_shapeRows.Children.Count;i++)
            {
                var row = (Border)_shapeRows.Children[i];
                row.Background = i == _shownActive ? _theme.AccentTint : _theme.InputBg;
                row.BorderBrush = i == _shownActive ? _theme.Accent : _theme.Border;
                if (_theme.IsIndustrial)
                {
                    row.BorderThickness = i == _shownActive ? new(3, 1, 1, 1) : new(1);
                    row.Padding = i == _shownActive ? new(2, 4, 4, 4) : new(4);
                }
            }
        }
    }

    private Border PathRow(int index, PortraitMaskShape shape)
    {
        var canvas = _canvas;
        bool Valid() => !_disposed && !IsBusy && canvas == _canvas && index < canvas.Shapes.Count &&
            canvas.Shapes[index] == shape && !canvas.EditingGesture;
        var row = new Border { Padding = new Thickness(4), BorderThickness = new Thickness(1), CornerRadius = _theme.FrameRadius(UiMetrics.Tile) };
        row.PointerEntered += (_,_) => canvas.Highlight(index);
        row.PointerExited += (_,_) => { if (canvas.HoverShape == index) canvas.Highlight(-1); };
        var brush = _theme.Editor.Operations[(int)shape.Operation];
        var thumb = new Border
        {
            Width = 36, Height = 38, Background = _theme.PanelAlt, CornerRadius = _theme.FrameRadius(UiMetrics.Chip),
            Padding = new Thickness(4), Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Icon { Data = canvas.ShapeGeometry(index), Fill = brush, Stretch = Stretch.Uniform,
                Opacity = shape.Hidden ? .35 : 1 }
        };
        ToolTip.SetTip(thumb,T("定位到这条路径", "Zoom to path"));
        thumb.PointerPressed += (_,e) =>
        {
            if (Valid() && e.GetCurrentPoint(thumb).Properties.IsLeftButtonPressed)
            { canvas.Locate(index); e.Handled = true; }
        };
        var title = Label(shape.Name ?? T($"路径 {index+1}", $"Path {index+1}"),bold:true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Background = Brushes.Transparent;
        ToolTip.SetTip(title,ShapeTitle(shape,index) + (shape.Locked ? "" : T(" · 双击重命名"," · Double-click to rename")));
        title.PointerPressed += (_,e) =>
        {
            if (!Valid() || !e.GetCurrentPoint(title).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (e.ClickCount == 2 && !shape.Locked)
            {
                var name = new TextBox { Width = 190, Text = title.Text, MaxLength = 40 };
                var fly = new Flyout { Content = name };
                name.KeyDown += (_,key) =>
                {
                    if (key.Key != Key.Enter) return;
                    key.Handled = true;
                    fly.Hide();
                    var value = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                    if (Valid() && shape.Name != value && value != title.Text)
                        canvas.ManagePath(index,shape with { Name = value });
                };
                fly.ShowMenuAt(title);
                name.Focus();
                name.SelectAll();
            }
            else canvas.SelectShape(index);
        };

        Button ActionButton(object content,string tip, Action? action = null)
        {
            var b = new Button { Content = content, Width = 25, Height = 23 };
            _theme.StyleStudioPath(b);
            ToolTip.SetTip(b,tip);
            if (action != null) b.Click += (_,_) => { if (Valid()) action(); };
            return b;
        }
        Icon Glyph(string path,bool active) => new() { Width = 14, Height = 14, Stretch = Stretch.Uniform,
            Data = Geometry.Parse(path), Stroke = active ? _theme.Accent : _theme.Muted, StrokeThickness = 1.5 };
        var eye = ActionButton(Glyph("M1,10 Q10,-3 19,10 Q10,23 1,10 Z M13,10 A3,3 0 1 0 7,10 A3,3 0 1 0 13,10" +
            (shape.Hidden ? " M2,2 L18,18" : ""),!shape.Hidden),shape.Hidden ? T("显示","Show") : T("隐藏","Hide"),
            () => canvas.ManagePath(index,shape with { Hidden = !shape.Hidden }));
        var padlock = ActionButton(Glyph("M3,9 H17 V19 H3 Z M10,12 V16 M6,9 V6 A4,4 0 0 1 14,6" +
            (shape.Locked ? " V9" : ""),shape.Locked),shape.Locked ? T("解锁","Unlock") : T("锁定","Lock"),
            () => canvas.ManagePath(index,shape with { Locked = !shape.Locked }));
        var more = ActionButton("⋯",T("更多路径操作","More path actions"));
        more.Click += (_,_) => { if (Valid()) ShowPathMenu(more,index,shape); };
        var op = new ComboBox { ItemsSource = Ops(), SelectedIndex = (int)shape.Operation, FontSize = UiTypography.Small,
            MinHeight = 23, Height = 24, MinWidth = 86, Padding = new Thickness(4,1), IsEnabled = !shape.Locked };
        op.SelectionChanged += (_,_) =>
        {
            if (!_sync && Valid() && op.SelectedIndex >= 0)
                canvas.SetShapeOperation(index,(PortraitMaskOperation)op.SelectedIndex);
        };
        var grip = Label("⠿",true,true);
        grip.Width = 16;
        grip.Foreground = shape.Locked ? _theme.Border : _theme.Muted;
        grip.Background = Brushes.Transparent;
        grip.VerticalAlignment = VerticalAlignment.Stretch;
        if (!shape.Locked) WireSort(grip,index,shape,Valid);
        var head = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), Children = { title,eye,padlock,more } };
        for (int i=1;i<4;i++) Grid.SetColumn(head.Children[i],i);
        var points = Label(T($"{shape.Points.Count} 点",$"{shape.Points.Count} pts"),true);
        _theme.StyleReadout(points);
        points.VerticalAlignment = VerticalAlignment.Center;
        var body = new StackPanel { Children = { head,new StackPanel { Orientation = Orientation.Horizontal,
            Spacing = 6, Children = { op,points } } } };
        Grid.SetColumn(thumb,1);
        Grid.SetColumn(body,2);
        row.Child = new Grid { ColumnDefinitions = new("Auto,Auto,*"), ColumnSpacing = 3, Children = { grip,thumb,body } };
        return row;
    }

    private void WireSort(Control grip,int index,PortraitMaskShape shape,Func<bool> valid)
    {
        grip.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        ToolTip.SetTip(grip,T("拖动改变布尔运算顺序","Drag to reorder mask operations"));
        IPointer? drag = null;
        int target = index;
        void Clear()
        {
            foreach (var child in _shapeRows.Children) child.Opacity = 1;
            drag = null;
        }
        grip.PointerPressed += (_,e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || !valid()) return;
            target = index;
            drag = e.Pointer;
            drag.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_,e) =>
        {
            if (drag != e.Pointer || !valid()) return;
            var p = e.GetPosition(_shapeRows);
            target = -1;
            for (int i=0;i<_shapeRows.Children.Count;i++)
            {
                var child = _shapeRows.Children[i];
                if (Math.Abs(child.Bounds.Center.Y-p.Y) <= child.Bounds.Height/2 + 2 &&
                    p.X >= 0 && p.X <= _shapeRows.Bounds.Width) target = i;
                child.Opacity = target == i && i != index ? .55 : 1;
            }
            if (target >= 0 && target != index) _shapeRows.Children[target].BringIntoView();
        };
        grip.PointerReleased += (_,e) =>
        {
            if (drag != e.Pointer) return;
            e.Pointer.Capture(null);
            Clear();
            if (target >= 0 && target != index && valid()) _canvas.ManagePath(index,shape,target-index);
            e.Handled = true;
        };
        grip.PointerCaptureLost += (_,_) => Clear();
    }
}
