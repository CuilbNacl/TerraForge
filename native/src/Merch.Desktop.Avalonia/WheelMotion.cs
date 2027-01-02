using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Merch.Desktop.Avalonia;

// One target per viewport. Only wheel input is interpolated, never a drag or a scrollbar.
internal sealed class WheelMotion
{
    private Control? _owner;
    private TopLevel? _root;
    private Vector _from, _target;
    private bool _zoom;
    private long _start;
    private bool _advanced;
    private int _duration;
    private Action<Vector, bool>? _apply;
    private int _generation;
    public Action? Interrupted { get; set; }

    // Avalonia may deliver high-resolution wheel or trackpad deltas as mouse input.
    // Preserve fractional packets directly, without a second round of inertia.
    public static bool Direct(PointerWheelEventArgs e) => e.Pointer.Type != PointerType.Mouse ||
        e.Delta.X != Math.Truncate(e.Delta.X) || e.Delta.Y != Math.Truncate(e.Delta.Y);

    // Each packet updates the actual canvas transform, including fractional detents.
    // Cancel only the preceding pan. There is no deferred zoom to lose on reversal.
    public double CanvasScale(double current, double steps, double min, double max, double factor = 1.10)
    {
        if (steps == 0 || !double.IsFinite(steps)) return current;
        Stop();
        return Math.Clamp(current * Math.Pow(factor, steps), min, max);
    }

    public void Zoom(Control owner, PointerWheelEventArgs e, double current, double factor,
        double min, double max, Action<double, bool> apply)
    {
        double steps = e.Delta.Y;
        if (steps == 0 || !double.IsFinite(steps)) return;
        // Interpolate in log space so inverse wheel steps have reciprocal scale factors.
        Move(owner, new Vector(Math.Log(current), 0), new Vector(steps * Math.Log(factor), 0),
            (v, done) => apply(Math.Clamp(Math.Exp(v.X), min, max), done), Direct(e),
            new Vector(Math.Log(min), 0), new Vector(Math.Log(max), 0), zoom: true);
    }

    public void Move(Control owner, Vector current, Vector delta, Action<Vector, bool> apply,
        bool direct, Vector? min = null, Vector? max = null, bool zoom = false)
    {
        if (delta == default || !double.IsFinite(delta.X) || !double.IsFinite(delta.Y)) return;
        if (_zoom != zoom || (direct && !zoom)) Stop();
        var previous = _owner == null ? current : _target;
        // A reversal must take effect at the visible position, even mid-flight.
        static double Next(double value, double end, double step) =>
            ((end - value) * step < 0 ? value : end) + step;
        // 3D distance still eases, but all packets count toward the same target.
        var next = zoom ? previous + delta :
            new Vector(Next(current.X, previous.X, delta.X), Next(current.Y, previous.Y, delta.Y));
        if (min is { } lo && max is { } hi)
            next = new Vector(Math.Clamp(next.X, lo.X, hi.X), Math.Clamp(next.Y, lo.Y, hi.Y));
        if (next == current) { Stop(); return; }
        if (direct || !UiTheme.AllowMotion() || TopLevel.GetTopLevel(owner) is not { } root || !owner.IsEffectivelyVisible)
        {
            Stop();
            apply(next, true);
            return;
        }
        if (_owner != null && next == _target) return;
        _from = current;
        _target = next;
        _apply = apply;
        _zoom = zoom;
        _duration = zoom ? 115 : 150;
        // A burst arriving faster than the display must not keep resetting the first frame.
        if (_owner == null || _advanced) _start = Stopwatch.GetTimestamp();
        _advanced = false;
        if (_owner != null) return;
        _owner = owner;
        _root = root;
        owner.DetachedFromVisualTree += Cancel;
        owner.SizeChanged += Cancel;
        owner.AddHandler(InputElement.PointerPressedEvent, Cancel, RoutingStrategies.Tunnel, true);
        root.AddHandler(InputElement.KeyDownEvent, Cancel, RoutingStrategies.Tunnel, true);
        if (root is Window window) window.Deactivated += Cancel;
        int generation = ++_generation;
        root.RequestAnimationFrame(Frame);

        void Frame(TimeSpan _)
        {
            if (generation != _generation) return;
            if (!owner.IsEffectivelyVisible || !owner.IsEffectivelyEnabled) { Stop(); return; }
            double t = Math.Min(1, Stopwatch.GetElapsedTime(_start).TotalMilliseconds / _duration);
            var value = t >= 1 ? _target : _from + (_target - _from) * (1 - Math.Pow(1 - t, 3));
            _advanced = true;
            var update = _apply!;
            if (t >= 1) Stop();
            update(value, t >= 1);
            if (generation == _generation) root.RequestAnimationFrame(Frame);
        }
    }

    private void Cancel(object? sender, EventArgs e)
    {
        Stop();
        Interrupted?.Invoke();
    }

    public void Stop()
    {
        if (_owner == null) return;
        _generation++;
        _owner.DetachedFromVisualTree -= Cancel;
        _owner.SizeChanged -= Cancel;
        _owner.RemoveHandler(InputElement.PointerPressedEvent, Cancel);
        _root!.RemoveHandler(InputElement.KeyDownEvent, Cancel);
        if (_root is Window window) window.Deactivated -= Cancel;
        _owner = null;
        _root = null;
        _apply = null;
    }
}

// Opt in individual content panels, leaving editor internals and native dropdowns alone.
internal sealed class WheelScrollViewer : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);
    internal WheelScroll Scroll { get; }

    static WheelScrollViewer()
    {
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((box, _) =>
        {
            if (!box.IsDropDownOpen)
            {
                box.PointerWheelChanged -= BlockDropDownChaining;
                return;
            }
            var parents = box.GetVisualAncestors().OfType<WheelScrollViewer>().ToArray();
            if (parents.Length == 0) return;
            foreach (var parent in parents) parent.Scroll.Stop();
            // The popup's own ScrollViewer gets the first chance during bubbling.
            // Consume any remainder here, even when the list has reached an edge.
            box.PointerWheelChanged += BlockDropDownChaining;
        });
    }

    private static void BlockDropDownChaining(object? sender, PointerWheelEventArgs e) => e.Handled = true;

    public WheelScrollViewer() => Scroll = new WheelScroll(this);
}

internal sealed class WheelListBox : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);
    private WheelScroll? _scroll;
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (e.NameScope.Find<ScrollViewer>("PART_ScrollViewer") is { } viewer)
            _scroll = new WheelScroll(viewer);
    }
    public void StopScroll() => _scroll?.Stop();
}

internal sealed class WheelScroll
{
    private readonly ScrollViewer _viewer;
    private readonly WheelMotion _motion = new();
    private bool _writing;
    public bool HorizontalStrip { get; set; }
    public Func<TextBox, bool>? IsNumericField { get; set; }

    public WheelScroll(ScrollViewer viewer)
    {
        _viewer = viewer;
        viewer.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        viewer.AddHandler(Control.RequestBringIntoViewEvent, (_, _) => Stop(), RoutingStrategies.Bubble, true);
        viewer.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty ||
                e.Property == ScrollViewer.ContentProperty || (e.Property == ScrollViewer.OffsetProperty && !_writing)) Stop();
        };
    }

    public void Stop() => _motion.Stop();
    private Vector Limit => new(Math.Max(0, _viewer.Extent.Width - _viewer.Viewport.Width),
        Math.Max(0, _viewer.Extent.Height - _viewer.Viewport.Height));

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.Delta == default) return;
        // A popup can route through its logical owner while living in another visual tree.
        // Let its native scroller handle the wheel before the sidebar can consume it.
        if (e.Source is Visual source && source != _viewer && !_viewer.IsVisualAncestorOf(source))
        {
            Stop();
            return;
        }
        // Respect logical panels' own item units and keyboard navigation.
        if (_viewer.Content is ILogicalScrollable { IsLogicalScrollEnabled: true }) return;
        for (var v = e.Source as Visual; v != null && v != _viewer; v = v.GetVisualParent())
        {
            if (v is ComboBox { IsDropDownOpen: true }) { Stop(); return; }
            if (v is TextBox { IsFocused: true } field && (field.AcceptsReturn ||
                (IsNumericField?.Invoke(field) == true && !e.KeyModifiers.HasFlag(KeyModifiers.Control))))
            {
                Stop();
                return;
            }
            if (v is WheelScrollViewer inner)
            {
                // An edge hand-off must also stop the old container's pending frames.
                if (inner.Scroll.CanMove(e.Delta)) { Stop(); return; }
                inner.Scroll.Stop();
            }
        }
        if (HorizontalStrip)
            By(new Vector(-100 * (e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X), 0), WheelMotion.Direct(e));
        else
            By(-e.Delta * 48, WheelMotion.Direct(e));
        // A slider under the cursor must not change at the end of the scroll range.
        e.Handled = true;
    }

    private bool CanMove(Vector delta)
    {
        var end = Limit;
        var p = _viewer.Offset;
        return delta.Y < 0 && p.Y < end.Y || delta.Y > 0 && p.Y > 0 ||
            delta.X < 0 && p.X < end.X || delta.X > 0 && p.X > 0;
    }

    public void By(Vector delta, bool direct = false) =>
        _motion.Move(_viewer, _viewer.Offset, delta, SetOffset, direct, default(Vector), Limit);

    private void SetOffset(Vector value, bool done)
    {
        _writing = true;
        try { _viewer.Offset = value; }
        finally { _writing = false; }
    }
}
