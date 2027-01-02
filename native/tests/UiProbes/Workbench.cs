// Windows off-screen regression checks. Run via scripts/verify-probe.ps1 with assets/shared/app-icon.png.
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Merch.Core;
using Merch.Rendering;

static class Entry
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        ProbeApp.Bin = args[0];
        ProbeApp.Package = args[1];
        ProbeApp.Evidence = args[2];
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string dep = Path.Combine(ProbeApp.Bin, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(dep) ? Assembly.LoadFrom(dep) : null;
        };
        return AppBuilder.Configure<ProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }
}

sealed class ProbeApp : Application
{
    public static string Bin = "", Package = "", Evidence = "";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        Directory.CreateDirectory(Evidence);
        var profile = Path.Combine(Evidence, "portable");
        Directory.CreateDirectory(profile);
        string assets = Path.Combine(Bin, "assets");
        var paths = PortablePaths.Resolve(["--portable-root", profile]);
        var assembly = Assembly.LoadFrom(Path.Combine(Bin, "Merch.Desktop.Avalonia.dll"));
        var win = (Window)Activator.CreateInstance(assembly.GetType("Merch.Desktop.Avalonia.MainWindow", true)!, assets, paths)!;
        win.Opacity = 0;
        win.ShowActivated = false;
        win.ShowInTaskbar = false;
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Position = new PixelPoint(-24000, -24000);
        win.Width = 1400;
        win.Height = 920;
        desktop.MainWindow = win;
        win.Opened += async (_, _) =>
        {
            int exit = 0;
            try
            {
                nint hwnd = win.TryGetPlatformHandle()?.Handle ?? 0;
                Require(hwnd != 0, "No window handle");
                Require(SetWindowPos(hwnd, 0, -24000, -24000, 0, 0, 0x0001 | 0x0004 | 0x0010), "Unable to move QA window off screen.");
                Require(GetWindowRect(hwnd, out var rect) && rect.Right < 0 && rect.Bottom < 0, "QA window not fully off screen.");
                win.Opacity = 1;
                Console.WriteLine($"Verified Win32 QA window is off screen: {rect.Left},{rect.Top}");
                await Verify(win);
            }
            catch (Exception error)
            {
                exit = 1;
                Console.Error.WriteLine(error);
            }
            finally
            {
                win.GetType().GetField("_confirmedClose", Flags)!.SetValue(win, true);
                win.Close();
                desktop.Shutdown(exit);
            }
        };
        base.OnFrameworkInitializationCompleted();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    private static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, Flags)!.GetValue(o)!;
    private static object? Call(object o, string name, params object? [] args) => o.GetType().GetMethods(Flags).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(o, args);
    private static void Require(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
    }

    private static void Click(object o, string name) => Field<Button>(o, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Wait(Func<bool> predicate, string stage)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate() && sw.ElapsedMilliseconds < 35000)
            await Task.Delay(40);
        Require(predicate(), "Timed out " + stage);
    }

    private static async Task Verify(Window win)
    {
        // The physical cursor remains on the user's monitor. Ignore its automatic WM_MOUSELEAVE only for this invisible test window.
        Win32Properties.AddWndProcHookCallback(win, (nint h, uint msg, nint w, nint l, ref bool handled) =>
        {
            if (msg == 0x2A3)
                handled = true;
            return 0;
        });
        var popupList = new List<Popup>();
        using var watcher = Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((p, e) =>
        {
            if (p.IsOpen)
                popupList.Add(p);
        });
        var pills = Field<List<(Button Btn, TemplateDefinition Def)>>(win, "_templatePills");
        Console.WriteLine("Screens=" + string.Join(",", win.Screens.All.Select(s => s.Bounds + " @" + s.Scaling)) + " scale=" + win.RenderScaling + " templates=" + string.Join(',', pills.Select(p => p.Def.Id)));
        async Task Ready()
        {
            await Task.Delay(230);
            await Wait(() => !Field<bool>(win, "_busy") && Field<int>(win, "_revision") == Field<int>(win, "_renderedRevision"), "render");
        }

        await Task.Delay(600);
        await Ready();
        var mouse = new Avalonia.Input.Pointer(5823, PointerType.Mouse, true);
        void Wheel(Control src, double y, KeyModifiers mods = KeyModifiers.None)
        {
            var root = TopLevel.GetTopLevel(src)!;
            var pos = src.TranslatePoint(new Point(src.Bounds.Width * .45, src.Bounds.Height * .44), root)!.Value;
            src.RaiseEvent(new PointerWheelEventArgs(src, mouse, root, pos, (ulong)Environment.TickCount64, new PointerPointProperties(), mods, new Vector(0, y)));
        }

        Call(win, "SetAppearance", true, true);
        await Ready();
        await (Task)Call(win, "ChooseTemplateAsync", pills.First(t => t.Def.Id == "pass1").Def)!;
        await Ready();
        // The list must own the wheel until the popup closes.
        var side = Field<ScrollViewer>(win, "_sidebarScroll");
        var box = Field<ComboBox>(win, "_factionSelect");
        async Task Menu()
        {
            box.BringIntoView();
            await Task.Delay(260);
            var orig = box.SelectedIndex;
            box.IsDropDownOpen = true;
            await Task.Delay(260);
            var pop = popupList.Last(p => p.IsOpen);
            var scroll = pop.Child!.GetVisualDescendants().Prepend(pop.Child).OfType<ScrollViewer>().First();
            Control Item() => scroll.GetVisualDescendants().OfType<ComboBoxItem>().First(i => i.TranslatePoint(default, scroll)!.Value.Y >= 0);
            Console.WriteLine($"popup={pop.Child} viewport={scroll.Viewport} extent={scroll.Extent} outer={side.Offset.Y} visible={box.IsEffectivelyVisible} sourceRoot={TopLevel.GetTopLevel(Item())}");
            double Y() => scroll.Offset.Y;
            var outer = side.Offset.Y;
            var start = Y();
            Wheel(Item(), -1);
            await Task.Delay(220);
            Console.WriteLine($"wheel inner {start}->{Y()} outer {outer}->{side.Offset.Y}");
            Require(Y() > start, "dropdown blocked");
            Near(side.Offset.Y, outer, "sidebar leaked");
            foreach (bool bottom in new[] { true, false })
            {
                scroll.Offset = new Vector(0, bottom ? scroll.Extent.Height : 0);
                await Task.Delay(120);
                double edge = Y();
                Wheel(Item(), bottom ? -1 : 1);
                await Task.Delay(200);
                Near(Y(), edge, "edge");
                Near(side.Offset.Y, outer, "edge leak");
            }

            Require(box.SelectedIndex == orig, "changed choice");
            box.IsDropDownOpen = false;
            await Task.Delay(150);
            var closedOffset = side.Offset.Y;
            Wheel(box, closedOffset > 60 ? 1 : -1);
            await Task.Delay(210);
            Require(side.Offset.Y != closedOffset && orig == box.SelectedIndex, "closed scroll");
            Console.WriteLine("closed sidebar ok");
        }

        foreach (bool ind in new[] { true, false })
            foreach (bool light in new[] { true, false })
            {
                Call(win, "SetAppearance", ind, light);
                await Ready();
                await Menu();
            }

        Call(win, "SetAppearance", true, true);
        await Ready();
        box.BringIntoView();
        await Task.Delay(200);
        Wheel(box, 1);
        await Task.Delay(25);
        box.IsDropDownOpen = true;
        var fixedY = side.Offset.Y;
        await Task.Delay(210);
        Near(side.Offset.Y, fixedY, "pending scroll");
        box.IsDropDownOpen = false;
        Console.WriteLine("PASS opening cancels pending scroll");
        var job = Field<ComboBox>(win, "_classSelect");
        if (job.IsEffectivelyVisible)
        {
            box = job;
            box.MaxDropDownHeight = 125;
            await Menu();
            Console.WriteLine("PASS class dropdown");
        }

        await (Task)Call(win, "HandleDroppedFileAsync", Package, null)!;
        await Ready();
        var rev = Field<int>(win, "_revision");
        var before = Call(win, "CaptureComposition");
        var stage = Field<Control>(win, "_stageOuter");
        var z = Field<Avalonia.Media.ScaleTransform>(win, "_stageZoomTransform");
        var card = Field<Control>(win, "_frontCardBorder");
        const KeyModifiers alt = KeyModifiers.Alt;
        async Task CheckZoom(Control target, Func<double> get, Func<Point> point, double factor)
        {
            var s = get();
            var anchor = point();
            int packets = 0;
            double err = 0;
            double[][] groups = [[1, .5, -.5, -1], [1, 1, -1, -1], [.25, .75, 1, -2]];
            foreach (var seq in groups)
            {
                double sum = 0;
                foreach (var y in seq)
                {
                    Wheel(target, y, alt);
                    sum += y;
                    Near(get(), s * Math.Pow(factor, sum), "instant zoom");
                    var diff = point() - anchor;
                    err = Math.Max(err, Math.Max(Math.Abs(diff.X), Math.Abs(diff.Y)));
                    if (seq[0] == .25)
                        await Task.Delay(44);
                    packets++;
                }

                await Task.Delay(160);
                Near(get(), s, "return and no tail");
            }

            Require(err < .001, "anchor drift");
            Console.WriteLine($"PASS {target.GetType().Name} packets={packets} mixed, reverse, delayed, anchor error={err}, start=end={get()}");
        }

        Point LocalPoint(Control c) => new Point(c.Bounds.Width * .45, c.Bounds.Height * .44);
        await CheckZoom(stage, () => z.ScaleX, () => stage.TranslatePoint(LocalPoint(stage), card)!.Value, 1.10);
        var prefs = Field<object>(win, "_canvasPrefs");
        prefs.GetType().GetProperty("ReverseWheel")!.SetValue(prefs, true);
        Wheel(stage, 1, alt);
        Near(z.ScaleX, 1 / 1.1, "reverse preference");
        Wheel(stage, -1, alt);
        prefs.GetType().GetProperty("ReverseWheel")!.SetValue(prefs, false);
        Wheel(stage, -1);
        await Task.Delay(35);
        Wheel(stage, .5, alt);
        var p = stage.TranslatePoint(LocalPoint(stage), card)!.Value;
        await Task.Delay(170);
        Require(p == stage.TranslatePoint(LocalPoint(stage), card)!.Value, "pan after scale");
        Call(win, "ResetStageCamera");
        Require(rev == Field<int>(win, "_revision") && Equals(before, Call(win, "CaptureComposition")), "document edit");
        Console.WriteLine("PASS reverse pref + interrupted pan, composition and revision unchanged");
        Click(win, "_tab3dBtn");
        await Ready();
        var av = Field<Control>(win, "_acrylic3DView");
        var vp = Field<Control>(av, "_viewport");
        await Wait(() => Field<int>(av, "_readyRev") == Field<int>(av, "_prepRev"), "3d");
        await Task.Delay(250);
        double D() => Field<float>(av, "_camDistance");
        double d = D();
        Wheel(vp, 1);
        Wheel(vp, .5);
        await Task.Delay(180);
        Require(Math.Abs(D() - d * Math.Pow(.9, 1.5)) < .001, "3d mixed");
        Wheel(vp, -1);
        await Task.Delay(35);
        Wheel(vp, 1);
        await Task.Delay(180);
        Require(Math.Abs(D() - d * Math.Pow(.9, 1.5)) < .001, "3d reverse");
        Console.WriteLine("PASS 3D independent distance");
        Click(win, "_tabCutoutBtn");
        await Field<Task>(win, "_studioOpen");
        var studio = Field<Control>(win, "_activeCutoutView");
        await Prop<Task>(studio, "InitialLoad");
        await Task.Delay(460);
        var cut = Field<Control>(studio, "_canvas");
        await CheckZoom(cut, () => Prop<double>(cut, "CamScale"), () => (Point)Call(cut, "ToDoc", LocalPoint(cut))!, 1.18);
        await CheckPen(win, studio, cut);
        // Reopening the draft recreates the canvas. Run the sampling checks on its replacement.
        studio = Field<Control>(win, "_activeCutoutView");
        await CheckSampling(win, Field<Control>(studio, "_canvas"));
    }

    private static T Prop<T>(object obj, string key) => (T)obj.GetType().GetProperty(key, Flags)!.GetValue(obj)!;
    private static void Near(double actual, double expected, string label) => Require(Math.Abs(actual - expected) < .00001, $"{label} {actual} vs {expected}");
    // Use pointer events so picking, dragging and undo run through the editor.
    private static async Task CheckPen(Window win, Control studio, Control cut)
    {
        var mouse = new Avalonia.Input.Pointer(5824, PointerType.Mouse, true);
        const KeyModifiers alt = KeyModifiers.Alt, ctrl = KeyModifiers.Control, shift = KeyModifiers.Shift;
        Point Win(Point q) => cut.TranslatePoint(q, win)!.Value;
        Point Screen(double x, double y) => (Point)Call(cut, "Screen", x, y)!;
        Point Anchor(MaskAnchor a) => Screen(a.X, a.Y);
        Point In(MaskAnchor a) => Screen(a.InX, a.InY);
        Point Out(MaskAnchor a) => Screen(a.OutX, a.OutY);
        MaskAnchor[] Draft() => Field<IEnumerable<MaskAnchor>>(cut, "_draft").ToArray();
        MaskAnchor Last() => Draft().Last();
        void AssertPt(Point p, Point q, string what) => Require(Math.Abs(p.X - q.X) < .01 && Math.Abs(p.Y - q.Y) < .01, $"{what} {p} expected {q}");
        void Press(Point p, KeyModifiers mods = 0, bool right = false)
        {
            var data = new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton, right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
            cut.RaiseEvent(new PointerPressedEventArgs(cut, mouse, win, Win(p), (ulong)Environment.TickCount64, data, mods, 1));
        }

        void Move(Point p, KeyModifiers mods = 0, bool down = false)
        {
            var data = new PointerPointProperties(down ? RawInputModifiers.LeftMouseButton : 0, PointerUpdateKind.Other);
            cut.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, cut, mouse, win, Win(p), (ulong)Environment.TickCount64, data, mods));
        }

        void Release(Point p, KeyModifiers mods = 0)
        {
            cut.RaiseEvent(new PointerReleasedEventArgs(cut, mouse, win, Win(p), (ulong)Environment.TickCount64, new PointerPointProperties(0, PointerUpdateKind.LeftButtonReleased), mods, MouseButton.Left));
        }

        void Drag(Point a, Point b, KeyModifiers mods = 0)
        {
            Press(a, mods);
            Move(b, mods, true);
            Release(b, mods);
            Move(b);
        }

        void Tap(Point a, KeyModifiers mods = 0)
        {
            Press(a, mods);
            Release(a, mods);
            Move(a);
        }

        byte[] Shot(string name)
        {
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(cut.Bounds.Width), (int)Math.Ceiling(cut.Bounds.Height)));
            bmp.Render(cut);
            var file = Path.Combine(Evidence, name + ".png");
            bmp.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return SHA256.HashData(File.ReadAllBytes(file));
        }

        var start = Screen(0, 0);
        var mid = new Point(cut.Bounds.Width / 2, cut.Bounds.Height / 2);
        var a = mid + new Point(-57, -106);
        var b = mid + new Point(50, -28);
        var c = mid + new Point(-30, 86);
        var d = mid + new Point(49, 60);
        Console.WriteLine($"canvas={cut.Bounds} doc origin={start} tool={Prop<object>(cut, "Tool")}");
        var h = a + new Point(32, -17);
        Press(a);
        Move(h, 0, true);
        Shot("drag");
        Release(h);
        Require(Draft().Length == 1, "first point");
        AssertPt(Out(Last()), h, "handle");
        AssertPt(In(Last()), a - (h - a), "mirror");
        Move(d);
        await Task.Delay(100);
        var one = Shot("one");
        var geo = Field<object>(cut, "_draftGeometry");
        Move(c);
        var two = Shot("hover");
        Require(one.SequenceEqual(two) && ReferenceEquals(geo, Field<object>(cut, "_draftGeometry")), "rubber band");
        Move(c, alt);
        Require(one.SequenceEqual(Shot("one-alt")), "handles differ with alt");
        Move(c);
        Console.WriteLine("PASS symmetric, idle handle, hover unchanged");
        var next = h + new Point(3, 21);
        Drag(h, next);
        Require(Draft().Length == 1, "extra point");
        AssertPt(Out(Last()), next, "direct");
        var inbound = In(Last());
        Drag(next, next + new Point(0, 16), alt);
        AssertPt(In(Last()), inbound, "alt split");
        AssertPt(Out(Last()), next + new Point(0, 16), "alt out");
        var delta = new Point(7, 10);
        var prev = Last();
        Drag(a, a + delta, ctrl);
        AssertPt(Anchor(Last()), a + delta, "ctrl");
        AssertPt(Out(Last()), Out(prev) + delta, "ctrl out");
        AssertPt(In(Last()), In(prev) + delta, "ctrl in");
        a += delta;
        Tap(c, ctrl);
        Require(Prop<object>(cut, "Tool").ToString() == "Pen" && Draft().Length == 1, "temporary selection");
        Drag(b, b + new Point(24, 21), shift);
        Require(Draft().Length == 2, "second");
        var end = Last();
        Near(Math.Round(end.OutX - end.X, 2), Math.Round(end.OutY - end.Y, 2), "shift");
        Shot("two");
        Tap(b, alt);
        AssertPt(In(Last()), In(end), "retract in");
        AssertPt(Out(Last()), b, "retract out");
        Call(cut, "Undo");
        Require(Last() == end, "undo");
        Call(cut, "Redo");
        AssertPt(Out(Last()), b, "redo");
        Call(cut, "Undo");
        Console.WriteLine("PASS direct, split, Ctrl, Shift, Alt-click, undo/redo");
        void Keypress(Key key, bool release = false, KeyModifiers mods = 0)
        {
            var args = new KeyEventArgs
            {
                Key = key,
                KeyModifiers = mods,
                RoutedEvent = release ? InputElement.KeyUpEvent : InputElement.KeyDownEvent,
                Source = cut
            };
            cut.RaiseEvent(args);
        }

        Drag(d, d + new Point(1, 0));
        var corner = Last();
        Require(Draft().Length == 3 && corner.X == corner.InX && corner.Y == corner.InY && corner.X == corner.OutX && corner.Y == corner.OutY, "jitter");
        Press(c, 0, true);
        Move(c);
        Require(Draft().Length == 2 && Last() == end, "pop");
        var popped = Shot("popped");
        Move(d);
        Require(popped.SequenceEqual(Shot("idle-pop")), "pop hover");
        var handle = Out(Last());
        var offset = handle + new Point(10, -9);
        Press(handle);
        Move(offset, 0, true);
        Require(Draft().Length == 2, "handle added point");
        AssertPt(Out(Last()), offset, "drag after pop");
        Keypress(Key.Escape);
        Release(offset);
        Require(Draft().Length == 2 && Last() == end, "esc restore");
        Console.WriteLine("PASS 1 DIP jitter, pop hover, drag after pop, Esc restores");
        Move(c);
        var idle = Shot("idle");
        Keypress(Key.LeftAlt, false, alt);
        Require(Field<bool>(cut, "_alt"), "alt down");
        Keypress(Key.LeftAlt, true);
        Require(!Field<bool>(cut, "_alt") && idle.SequenceEqual(Shot("released-alt")), "alt up");
        Keypress(Key.A);
        Require(Prop<object>(cut, "Tool").ToString() == "Select", "A select");
        var old = Draft()[0];
        Drag(Anchor(old), Anchor(old) + new Point(12, 3));
        Require(Draft().Length == 2 && Last() == end, "select edit");
        AssertPt(Anchor(Draft()[0]), Anchor(old) + new Point(12, 3), "edit");
        Call(cut, "Undo");
        Keypress(Key.P);
        Require(Prop<object>(cut, "Tool").ToString() == "Pen" && Draft()[0] == old && Last() == end, "return to pen");
        Console.WriteLine("PASS Alt key release, A moves prior point, undo, P returns");
        Drag(c, c + new Point(-28, 9));
        var saved = Draft();
        var savedView = Shot("three");
        Require(saved.Length == 3, "three");
        var path = Path.Combine(Evidence, "pen.tfproj");
        await (Task)Call(win, "WriteProjectAsync", path, false)!;
        await (Task)Call(win, "LoadProjectFileAsync", path, false)!;
        // The project loader awaits studio creation and restores its own canvas.
        await Prop<Task>(Field<Control>(win, "_activeCutoutView"), "InitialLoad");
        await Task.Delay(250);
        studio = Field<Control>(win, "_activeCutoutView");
        cut = Field<Control>(studio, "_canvas");
        Require(saved.SequenceEqual(Draft()), "round trip");
        Require(savedView.SequenceEqual(Shot("reopen")), "reopened preview changed");
        var first = Anchor(saved[0]);
        Move(first);
        Shot("close-hint");
        Tap(first);
        Require(Draft().Length == 0 && Prop<PortraitMask>(cut, "Mask").Shapes.Last().Points.SequenceEqual(saved), "close");
        Call(cut, "Undo");
        Require(Draft().SequenceEqual(saved), "undo close");
        var k = new KeyEventArgs
        {
            Key = Key.Enter,
            RoutedEvent = InputElement.KeyDownEvent,
            Source = cut
        };
        cut.RaiseEvent(k);
        Require(Draft().Length == 0 && Prop<PortraitMask>(cut, "Mask").Shapes.Last().Points.SequenceEqual(saved), "Enter");
        Console.WriteLine("PASS back, draft project round trip, click closure, undo and Enter");
    }

    // Count gray pixels at a known black/white edge at physical display resolution.
    private static async Task CheckSampling(Window win, Control cut)
    {
        var mouse = new Avalonia.Input.Pointer(5825, PointerType.Mouse, true);
        double dpi = win.RenderScaling;
        double Scale() => Prop<double>(cut, "CamScale");
        var transform = Prop<object>(cut, "Transform");
        object Placement(float factor) => Activator.CreateInstance(transform.GetType(), factor, 0f, 0f)!;
        void Wheel(Control target, double step)
        {
            var p = target.TranslatePoint(new Point(target.Bounds.Width * .47, target.Bounds.Height * .43), win)!.Value;
            var args = new PointerWheelEventArgs(target, mouse, win, p, (ulong)Environment.TickCount64, new PointerPointProperties(), KeyModifiers.Alt, new Vector(0, step));
            target.RaiseEvent(args);
            Require(args.Handled, "wheel");
        }

        SkiaSharp.SKBitmap Sample(int n)
        {
            var bmp = new SkiaSharp.SKBitmap(n, n);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    bmp.SetPixel(x, y, ((x + y) & 1) == 0 ? SkiaSharp.SKColors.Black : SkiaSharp.SKColors.White);
            return bmp;
        }

        double Pitch()
        {
            var rect = Prop<SkiaSharp.SKRect>(cut, "SourceRect");
            return dpi * Math.Min(rect.Width / Prop<int>(cut, "NaturalWidth"), rect.Height / Prop<int>(cut, "NaturalHeight"));
        }

        void Zoom(double pitch)
        {
            Call(cut, "ZoomTo", pitch / Pitch());
            var r = Prop<SkiaSharp.SKRect>(cut, "SourceRect");
            Call(cut, "CenterOn", new Point(r.MidX + .23, r.MidY - .35));
            Near(Scale() * Pitch(), pitch, "pitch");
        }

        int Pixels(string label, bool hard, bool split = false)
        {
            var size = new PixelSize((int)Math.Round(cut.Bounds.Width * dpi), (int)Math.Round(cut.Bounds.Height * dpi));
            using var rt = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96 * dpi, 96 * dpi));
            rt.Render(cut);
            var file = Path.Combine(Evidence, label + ".png");
            rt.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            using var bmp = SkiaSharp.SKBitmap.Decode(file);
            int gray = 0, black = 0, white = 0, min = 255, max = 0;
            for (int y = -24; y < 24; y++)
                for (int x = -48; x < 48; x++)
                {
                    if (split && Math.Abs(x) < 24)
                        continue;
                    var p = bmp.GetPixel(bmp.Width / 2 + x, bmp.Height / 2 + y);
                    min = Math.Min(min, (int)p.Red);
                    max = Math.Max(max, (int)p.Red);
                    if (p.Red == 0 && p.Green == 0 && p.Blue == 0)
                        black++;
                    else if (p.Red == 255 && p.Green == 255 && p.Blue == 255)
                        white++;
                    else
                        gray++;
                }

            Console.WriteLine($"{label} zoom={Scale():F4} pitch={Scale() * Pitch():F3} gray={gray} black={black} white={white}");
            Require(max - min > 60, "missing image contrast");
            Require(hard ? gray == 0 && black > 0 && white > 0 : gray > 0, label);
            return gray;
        }

        Call(cut, "SetReference", false, .5f);
        var sample = Sample(384);
        Call(cut, "SetSource", sample, Placement(1), null, 0);
        Zoom(3.85);
        Pixels("smooth", false);
        Zoom(4.05);
        Pixels("pixel", true);
        Zoom(7.5);
        Pixels("large", true);
        var export = CutoutRaster.Bake(sample, 85, 85, SkiaSharp.SKRect.Create(84.6f, 84.6f), null).Character.Pixels;
        Require(export.Any(v => v > 0 && v < 255), "export changed");
        Console.WriteLine("BAKE " + Convert.ToHexString(SHA256.HashData(export)));
        var pt = new Point(cut.Bounds.Width * .47, cut.Bounds.Height * .43);
        Point Anchor() => (Point)Call(cut, "ToDoc", pt)!;
        var a = Anchor();
        double start = Scale(), sum = 0;
        foreach (double delta in new[] { 1.0, .5, -.5, -1.0 })
        {
            Wheel(cut, delta);
            sum += delta;
            Near(Scale(), start * Math.Pow(1.18, sum), "zoom");
            Near(Anchor().X, a.X, "x");
            Near(Anchor().Y, a.Y, "y");
        }

        await Task.Delay(155);
        Near(Scale(), start, "no tail");
        Console.WriteLine("PASS wheel factor, mixed packets, reverse, anchor, no tail");
        var mode = Prop<object>(cut, "Preview").GetType();
        Call(cut, "SetPreview", Enum.Parse(mode, "Split"));
        Pixels("split", true, true);
        Call(cut, "SetPreview", Enum.Parse(mode, "Overlay"));
        Call(cut, "SetTransform", Placement(.5f));
        Pixels("placed-half", false);
        Call(cut, "SetTransform", Placement(1));
        Pixels("placed-full", true);
        Zoom(3.85);
        Pixels("smooth-again", false);
        Call(cut, "SetSource", Sample(96), Placement(1), null, 0);
        Zoom(5);
        Pixels("small", true);
        Console.WriteLine("PASS preview threshold, split, placement, return, small image");
        Call(cut, "SetSourceWithMips", new[] { Sample(96) }, 384, 384, Placement(.20f), null, 0, null);
        Zoom(5);
        Require(!Prop<bool>(cut, "HighResolution"), "proxy state");
        Pixels("proxy", false);
        Call(cut, "ConfigureDetail", (Func<SkiaSharp.SKBitmap>)(() => Sample(384)));
        await Wait(() => Prop<bool>(cut, "HighResolution"), "HD");
        Pixels("full", true);
        double before = Scale();
        Wheel(cut, 1);
        Near(Scale(), before * 1.18, "wheel factor");
        Pixels("after-wheel", true);
        Wheel(cut, -1);
        Near(Scale(), before, "wheel return");
        Console.WriteLine("PASS proxy stays smooth, HD pixels after load and Alt wheel");
    }
}
