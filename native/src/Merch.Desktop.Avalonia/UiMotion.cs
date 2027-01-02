using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

// Each run owns its frame callback. Finishing synchronously makes a queued frame inert.
internal sealed class UiMotion
{
    private Action? _finish;
    private int _generation;

    public void Stop()
    {
        ++_generation;
        var finish = _finish;
        _finish = null;
        finish?.Invoke();
    }

    public void Run(Control owner, int milliseconds, SplineEasing curve, Action<double> draw, Action finish)
    {
        Stop();
        if (!owner.IsEffectivelyVisible || TopLevel.GetTopLevel(owner) is not { } root)
        {
            finish();
            return;
        }
        int generation = _generation;
        long start = Stopwatch.GetTimestamp();
        _finish = finish;
        draw(0);
        root.RequestAnimationFrame(Frame);

        void Frame(TimeSpan _)
        {
            if (generation != _generation) return;
            double t = Stopwatch.GetElapsedTime(start).TotalMilliseconds / milliseconds;
            if (t >= 1 || !owner.IsEffectivelyVisible || TopLevel.GetTopLevel(owner) != root)
            {
                Stop();
                return;
            }
            draw(curve.Ease(t));
            if (generation == _generation) root.RequestAnimationFrame(Frame);
        }
    }

    // A newly shown UserControl can be attached one layout pass before its toolbar.
    // Request frames from the module while only transforming its child.
    public void Enter(Control body, Control? module = null, double offset = 4)
    {
        Stop();
        if (body.RenderTransform != null || body.Opacity != 1) return;
        var shift = new TranslateTransform();
        body.RenderTransform = shift;
        bool menu = module == null;
        Run(module ?? body, menu ? 220 : 250, menu ? new(.16, 1, .3, 1) : new(.22, 1, .36, 1), t =>
        {
            body.Opacity = .2 + .8 * t;
            shift.Y = offset * (1 - t);
        }, () =>
        {
            body.Opacity = 1;
            body.RenderTransform = null;
        });
    }
}

internal static class MenuMotion
{
    public static void ShowMenuAt(this Flyout menu, Control anchor)
    {
        // Let Fluent position and flip the popup first. Placement still says Bottom after a flip.
        menu.ShowAt(anchor);
        if (!menu.IsOpen || !UiTheme.AllowMotion() || menu.Content is not Control body ||
            TopLevel.GetTopLevel(body) == null || TopLevel.GetTopLevel(anchor) == null) return;
        var above = body.PointToScreen(new Point(0, body.Bounds.Height / 2)).Y <
                    anchor.PointToScreen(new Point(0, anchor.Bounds.Height / 2)).Y;
        var entrance = new UiMotion();
        menu.Closed += (_, _) => entrance.Stop();
        entrance.Enter(body, offset: above ? 5 : -5);
    }
}
