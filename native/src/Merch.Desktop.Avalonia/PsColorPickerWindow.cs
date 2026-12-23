using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

/// <summary>
/// Simplified Photoshop-style color picker built with pure GPU vector LinearGradientBrush layers:
/// - Zero WriteableBitmap (eliminates stale tile / rectangular banding artifacts completely!)
/// - Exact Win32 GetWindowRect physical-pixel bounds check for default-ON eyedropper
/// - Hover preview color is separated from committed HSV so clicking OK always commits the displayed color
/// - Clean single # prefix (no duplicate '# #rrggbb') and persistent portable Swatches
/// </summary>
internal sealed class PsColorPickerWindow : Window
{
    private const int SbSize = 256;
    private const int HueW = 24;
    private const int HueH = 256;

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out WinPoint pt);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out WinRect rect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [StructLayout(LayoutKind.Sequential)] private struct WinPoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct WinRect { public int Left, Top, Right, Bottom; }

    private readonly SwatchStore _swatches;
    private readonly bool _english;
    private readonly UiTheme _theme;
    private readonly Color _initialColor;

    private double _h; // 0..360
    private double _s; // 0..1
    private double _v; // 0..1
    private bool _suppressHex;
    private bool _dragSb;
    private bool _dragHue;
    private bool _eyedropperDownSeen;
    private bool _closed;

    // Pure GPU gradient layers (no WriteableBitmap!)
    private readonly Border _sbHueLayer = new() { Width = SbSize, Height = SbSize };
    private readonly Border _sbValueLayer = new()
    {
        Width = SbSize,
        Height = SbSize,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 1)]
        }
    };
    private readonly Canvas _sbOverlay = new() { Width = SbSize, Height = SbSize };
    private readonly Canvas _hueOverlay = new() { Width = HueW + 16, Height = HueH };
    private readonly Border _sbRing = new() { Width = 14, Height = 14, CornerRadius = new CornerRadius(99), BorderThickness = new Thickness(1.8), IsHitTestVisible = false };
    private readonly Polygon _hueTriL = new() { Points = [new Point(0, -5), new Point(7, 0), new Point(0, 5)], Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 0.7, IsHitTestVisible = false };
    private readonly Polygon _hueTriR = new() { Points = [new Point(7, -5), new Point(0, 0), new Point(7, 5)], Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 0.7, IsHitTestVisible = false };
    private readonly Border _newSwatch = new() { Height = 44, CornerRadius = new CornerRadius(4, 4, 0, 0) };
    private readonly Border _curSwatch = new() { Height = 44, CornerRadius = new CornerRadius(0, 0, 4, 4), Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly Border _hoverChip = new() { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), IsVisible = false };
    private readonly TextBlock _hoverText = new() { FontSize = 11, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), IsVisible = false };
    private readonly TextBox _hexBox = new() { Width = 90, MaxLength = 6, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace") };
    private readonly TextBlock _eyeStatus = new() { FontSize = 11 };
    private readonly WrapPanel _swatchPanel = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
    private readonly DispatcherTimer? _eyedropperTimer;

    public string? SelectedHex { get; private set; }

    public PsColorPickerWindow(string initialHex, SwatchStore swatches, UiTheme theme, bool english)
    {
        _swatches = swatches;
        _theme = theme;
        _english = english;

        string norm = SwatchStore.Normalize(initialHex) ?? "#159ecf";
        _initialColor = Color.Parse(norm);
        (_h, _s, _v) = RgbToHsv(_initialColor.R, _initialColor.G, _initialColor.B);

        Title = I18n.T(english, "拾色器（默认开启吸色管）", "Color Picker (Eyedropper Active)");
        Width = 490;
        Height = 428;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = theme.Panel;
        Topmost = true;

        _sbOverlay.Children.Add(_sbRing);
        var sbHost = new Border
        {
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Cross),
            ClipToBounds = true,
            Child = new Grid { Children = { _sbHueLayer, _sbValueLayer, _sbOverlay } }
        };
        sbHost.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(sbHost).Properties.IsLeftButtonPressed) return;
            _dragSb = true;
            UpdateSbFromPoint(e.GetPosition(sbHost));
            e.Pointer.Capture(sbHost);
        };
        sbHost.PointerMoved += (_, e) => { if (_dragSb) UpdateSbFromPoint(e.GetPosition(sbHost)); };
        sbHost.PointerReleased += (_, e) => { _dragSb = false; e.Pointer.Capture(null); };
        sbHost.PointerCaptureLost += (_, _) => _dragSb = false;

        // Pure GPU 7-stop Hue rainbow bar
        var hueBar = new Border
        {
            Width = HueW,
            Height = HueH,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromRgb(255, 0, 0), 0.0 / 6.0),
                    new GradientStop(Color.FromRgb(255, 255, 0), 1.0 / 6.0),
                    new GradientStop(Color.FromRgb(0, 255, 0), 2.0 / 6.0),
                    new GradientStop(Color.FromRgb(0, 255, 255), 3.0 / 6.0),
                    new GradientStop(Color.FromRgb(0, 0, 255), 4.0 / 6.0),
                    new GradientStop(Color.FromRgb(255, 0, 255), 5.0 / 6.0),
                    new GradientStop(Color.FromRgb(255, 0, 0), 6.0 / 6.0)
                ]
            }
        };
        _hueOverlay.Children.Add(_hueTriL);
        _hueOverlay.Children.Add(_hueTriR);
        var hueInner = new Grid { Width = HueW + 16, Height = HueH, Background = Brushes.Transparent };
        var hueImgBorder = new Border
        {
            Width = HueW + 2,
            Height = HueH + 2,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = hueBar
        };
        hueInner.Children.Add(hueImgBorder);
        hueInner.Children.Add(_hueOverlay);
        hueInner.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        hueInner.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(hueInner).Properties.IsLeftButtonPressed) return;
            _dragHue = true;
            UpdateHueFromPoint(e.GetPosition(hueInner));
            e.Pointer.Capture(hueInner);
        };
        hueInner.PointerMoved += (_, e) => { if (_dragHue) UpdateHueFromPoint(e.GetPosition(hueInner)); };
        hueInner.PointerReleased += (_, e) => { _dragHue = false; e.Pointer.Capture(null); };
        hueInner.PointerCaptureLost += (_, _) => _dragHue = false;

        _curSwatch.Background = new SolidColorBrush(_initialColor);
        _curSwatch.PointerPressed += (_, _) =>
        {
            (_h, _s, _v) = RgbToHsv(_initialColor.R, _initialColor.G, _initialColor.B);
            UpdateSbHueBrush();
            SyncUi();
        };
        ToolTip.SetTip(_curSwatch, I18n.T(english, "点击还原当前色", "Click to revert"));

        var compareBox = new Border
        {
            Width = 114,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true,
            Child = new StackPanel { Children = { _newSwatch, _curSwatch } }
        };

        var hexRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "#", FontSize = 13, FontWeight = FontWeight.Bold, Foreground = theme.Muted, VerticalAlignment = VerticalAlignment.Center },
                _hexBox
            }
        };

        _hexBox.MaxLength = 7;
        var okBtn = new Button { Content = I18n.T(english, "确定", "OK"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var cancelBtn = new Button { Content = I18n.T(english, "取消", "Cancel"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var addSwatchBtn = new Button { Content = I18n.T(english, "添加到色板", "Add Swatch"), HorizontalAlignment = HorizontalAlignment.Stretch };
        UiTheme.StyleButton(okBtn, theme.Accent, theme.AccentInk, theme.Accent, weight: FontWeight.Bold, padding: new Thickness(10, 6));
        UiTheme.StyleButton(cancelBtn, theme.PanelAlt, theme.Text, theme.Border, padding: new Thickness(10, 6));
        UiTheme.StyleButton(addSwatchBtn, theme.AccentTint, theme.Accent, theme.AccentTintBorder, weight: FontWeight.SemiBold, padding: new Thickness(10, 6));

        okBtn.Click += (_, _) =>
        {
            if (SwatchStore.Normalize(_hexBox.Text) is null) return;
            SelectedHex = CurrentHex();
            Close(true);
        };
        cancelBtn.Click += (_, _) => { SelectedHex = null; Close(false); };
        addSwatchBtn.Click += (_, _) =>
        {
            if (SwatchStore.Normalize(_hexBox.Text) is null) return;
            _swatches.Add(CurrentHex());
            RebuildSwatches();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                SelectedHex = null;
                Close(false);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && okBtn.IsEnabled)
            {
                SelectedHex = CurrentHex();
                Close(true);
                e.Handled = true;
            }
        };

        _hoverChip.BorderBrush = theme.Border;
        _hoverText.Foreground = theme.Muted;
        var hoverRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _hoverChip, _hoverText } };

        var rightCol = new StackPanel
        {
            Spacing = 8,
            Width = 136,
            Children =
            {
                new TextBlock { Text = I18n.T(english, "新的 / 当前", "New / Current"), FontSize = 11, Foreground = theme.Muted, HorizontalAlignment = HorizontalAlignment.Center },
                compareBox,
                hexRow,
                okBtn,
                cancelBtn,
                addSwatchBtn
            }
        };

        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { sbHost, hueInner, rightCol } };

        _eyeStatus.Foreground = theme.Accent;
        _eyeStatus.Text = OperatingSystem.IsWindows()
            ? I18n.T(english, "吸色管默认开启：移至窗口外单击即可取色", "Eyedropper active: click outside window to sample")
            : I18n.T(english, "拖拽色块/色相条调色，或点选下方色板", "Drag SB/Hue or pick a swatch below");
        var eyeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        eyeRow.Children.Add(_eyeStatus);
        Grid.SetColumn(hoverRow, 1);
        eyeRow.Children.Add(hoverRow);

        var swatchCard = new Border
        {
            Background = theme.PanelAlt,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = I18n.T(english, "色板（左键选用 · 右键删除）", "Swatches (Left-click apply · Right-click delete)"), FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = theme.Muted },
                    new ScrollViewer { MaxHeight = 64, Content = _swatchPanel }
                }
            }
        };

        Content = new StackPanel { Spacing = 10, Margin = new Thickness(16), Children = { topRow, eyeRow, swatchCard } };

        _hexBox.TextChanged += (_, _) =>
        {
            if (_suppressHex) return;
            var normalized = SwatchStore.Normalize(_hexBox.Text);
            bool valid = normalized is not null;
            okBtn.IsEnabled = valid;
            addSwatchBtn.IsEnabled = valid;
            _hexBox.BorderBrush = valid ? theme.Border : theme.DangerText;
            if (!valid) return;
            var c = Color.Parse(normalized!);
            (_h, _s, _v) = RgbToHsv(c.R, c.G, c.B);
            UpdateSbHueBrush();
            SyncUi(updateHexText: false);
        };

        UpdateSbHueBrush();
        RebuildSwatches();
        SyncUi();

        if (OperatingSystem.IsWindows())
        {
            _eyedropperDownSeen = (GetAsyncKeyState(0x01) & 0x8000) != 0;
            _eyedropperTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            _eyedropperTimer.Tick += OnEyedropperTick;
            _eyedropperTimer.Start();
        }

        Closed += (_, _) =>
        {
            _closed = true;
            _eyedropperTimer?.Stop();
        };
    }

    private void OnEyedropperTick(object? sender, EventArgs e)
    {
        if (_closed || _dragSb || _dragHue) return;
        if (!GetCursorPos(out var pt)) return;
        bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0;

        // Compare in exact same Win32 physical pixel coordinate space using GetWindowRect
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        bool inside = false;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var wr))
            inside = pt.X >= wr.Left && pt.X <= wr.Right && pt.Y >= wr.Top && pt.Y <= wr.Bottom;

        if (inside)
        {
            _hoverChip.IsVisible = false;
            _hoverText.IsVisible = false;
            _eyedropperDownSeen = down;
            return;
        }

        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc != IntPtr.Zero)
        {
            try
            {
                uint colorRef = GetPixel(hdc, pt.X, pt.Y);
                if (colorRef != 0xFFFFFFFF)
                {
                    byte r = (byte)(colorRef & 0xFF);
                    byte g = (byte)((colorRef >> 8) & 0xFF);
                    byte b = (byte)((colorRef >> 16) & 0xFF);
                    if (down && !_eyedropperDownSeen)
                    {
                        (_h, _s, _v) = RgbToHsv(r, g, b);
                        UpdateSbHueBrush();
                        SyncUi();
                        _eyeStatus.Text = I18n.T(_english, $"已吸取 {CurrentHex()}，点「确定」应用", $"Sampled {CurrentHex()} — click OK");
                    }
                    else
                    {
                        // Show hover preview separately so committed HSV & #hex always stay consistent!
                        _hoverChip.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
                        _hoverText.Text = $"#{r:x2}{g:x2}{b:x2}";
                        _hoverChip.IsVisible = true;
                        _hoverText.IsVisible = true;
                    }
                }
            }
            finally { ReleaseDC(IntPtr.Zero, hdc); }
        }
        _eyedropperDownSeen = down;
    }

    private void UpdateSbHueBrush()
    {
        var (hr, hg, hb) = HsvToRgb(_h, 1.0, 1.0);
        _sbHueLayer.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Colors.White, 0), new GradientStop(Color.FromRgb(hr, hg, hb), 1)]
        };
    }

    private void RebuildSwatches()
    {
        _swatchPanel.Children.Clear();
        foreach (string hex in _swatches.Colors)
        {
            string captured = hex;
            var btn = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(4),
                Background = Brush.Parse(captured),
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            ToolTip.SetTip(btn, captured);
            btn.PointerPressed += (_, e) =>
            {
                var props = e.GetCurrentPoint(btn).Properties;
                if (props.IsRightButtonPressed) { _swatches.Remove(captured); RebuildSwatches(); e.Handled = true; }
                else if (props.IsLeftButtonPressed)
                {
                    var c = Color.Parse(captured);
                    (_h, _s, _v) = RgbToHsv(c.R, c.G, c.B);
                    UpdateSbHueBrush();
                    SyncUi();
                    e.Handled = true;
                }
            };
            _swatchPanel.Children.Add(btn);
        }
    }

    private void UpdateSbFromPoint(Point pt)
    {
        _s = Math.Clamp(pt.X / SbSize, 0.0, 1.0);
        _v = Math.Clamp(1.0 - pt.Y / SbSize, 0.0, 1.0);
        SyncUi();
    }

    private void UpdateHueFromPoint(Point pt)
    {
        _h = Math.Clamp(pt.Y / HueH * 360.0, 0.0, 359.999);
        UpdateSbHueBrush();
        SyncUi();
    }

    private void SyncUi(bool updateHexText = true)
    {
        var (r, g, b) = HsvToRgb(_h, _s, _v);
        _newSwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        Canvas.SetLeft(_sbRing, _s * SbSize - 7);
        Canvas.SetTop(_sbRing, (1.0 - _v) * SbSize - 7);
        _sbRing.BorderBrush = _v > 0.55 && _s < 0.45 ? Brushes.Black : Brushes.White;

        double hy = _h / 360.0 * HueH;
        Canvas.SetLeft(_hueTriL, 0);
        Canvas.SetTop(_hueTriL, hy);
        Canvas.SetLeft(_hueTriR, HueW + 9);
        Canvas.SetTop(_hueTriR, hy);

        if (updateHexText)
        {
            _suppressHex = true;
            _hexBox.Text = $"{r:x2}{g:x2}{b:x2}";
            _suppressHex = false;
        }
    }

    private string CurrentHex()
    {
        var (r, g, b) = HsvToRgb(_h, _s, _v);
        return $"#{r:x2}{g:x2}{b:x2}";
    }

    private static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
        double m = v - c;
        double r1 = 0, g1 = 0, b1 = 0;
        if (h < 60) { r1 = c; g1 = x; }
        else if (h < 120) { r1 = x; g1 = c; }
        else if (h < 180) { g1 = c; b1 = x; }
        else if (h < 240) { g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; b1 = c; }
        else { r1 = c; b1 = x; }
        return ((byte)Math.Round((r1 + m) * 255), (byte)Math.Round((g1 + m) * 255), (byte)Math.Round((b1 + m) * 255));
    }

    private static (double H, double S, double V) RgbToHsv(byte r, byte g, byte b)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double delta = max - min;
        double h = 0;
        if (delta > 1e-6)
        {
            if (max == rd) h = 60 * ((gd - bd) / delta % 6);
            else if (max == gd) h = 60 * ((bd - rd) / delta + 2);
            else h = 60 * ((rd - gd) / delta + 4);
            if (h < 0) h += 360;
        }
        double s = max <= 1e-6 ? 0 : delta / max;
        return (h, s, max);
    }
}
