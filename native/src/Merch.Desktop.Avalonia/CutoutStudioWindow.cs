using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Merch.Core;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed class CutoutStudioView : UserControl
{
    private sealed record CutoutState(PortraitMaskShape[] Shapes, MaskAnchor[] Draft, bool StartOpaque, bool Invert, float FeatherPx);

    private readonly string _templateId;
    private readonly int _docW;
    private readonly int _docH;
    private readonly float _portraitScale;
    private readonly float _portraitX;
    private readonly float _portraitY;
    private readonly SKBitmap? _portrait;
    private readonly bool _english;
    private readonly List<MaskAnchor> _currentPoints = [];
    private readonly List<PortraitMaskShape> _shapes = [];
    private readonly Stack<CutoutState> _undo = new();
    private readonly Stack<CutoutState> _redo = new();
    private readonly Image _canvasImage = new() { Stretch = Stretch.Uniform };
    private readonly ComboBox _opBox = new() { SelectedIndex = 0 };
    private readonly ComboBox _toolBox = new() { SelectedIndex = 0 };
    private readonly ComboBox _viewBox = new() { SelectedIndex = 0 };
    private readonly CheckBox _startOpaqueBox = new();
    private readonly CheckBox _invertBox = new();
    private readonly Slider _featherSlider = new() { Minimum = 0, Maximum = 24, Value = 0 };
    private readonly TextBlock _hint = new() { Foreground = Brush.Parse("#9ba6b7"), FontSize = 12 };
    private (int ShapeIdx, int PointIdx, int Part)? _dragTarget; // Part: 0=anchor, 1=inHandle, 2=outHandle, 3=pullSymmetric; ShapeIdx==-1 for draft
    private SKPoint _dragStartDoc;
    private bool _dragMoved;
    private WriteableBitmap? _bitmap;
    private float _docDrawW = 640f;
    private float _docDrawH = 640f;
    private int _previewW = 640;
    private int _previewH = 640;
    private float _previewScale = 1f;
    private bool _suppressHistory;
    private bool _featherGestureActive;
    private CutoutState _lastState = new([], [], false, false, 0f);

    public PortraitMask? ResultMask { get; private set; }
    public event Action<PortraitMask?>? MaskApplied;

    public CutoutStudioView(
        string templateId, int docW, int docH, ReadOnlyMemory<byte> portraitBytes,
        PortraitMask? existingMask, bool english,
        float portraitScale = 1f, float portraitX = 0f, float portraitY = 0f,
        bool alphaLevelsEnabled = false, int alphaBlack = 175, int alphaWhite = 241, float alphaGamma = 1f,
        string? portraitFilePath = null)
    {
        _templateId = templateId;
        _docW = docW;
        _docH = docH;
        _portraitScale = portraitScale;
        _portraitX = portraitX;
        _portraitY = portraitY;
        _english = english;
        bool useFile = !string.IsNullOrWhiteSpace(portraitFilePath) && File.Exists(portraitFilePath);
        if (useFile || !portraitBytes.IsEmpty)
        {
            using Stream ps = useFile ? File.OpenRead(portraitFilePath!) : new MemoryStream(portraitBytes.ToArray(), false);
            var bmp = Merch.Rendering.BitmapDecodeCache.DecodeStreamBounded(ps, 2560, "The portrait could not be decoded.");
            if (alphaLevelsEnabled)
                ApplyAlphaLevels(bmp, alphaBlack, alphaWhite, alphaGamma);
            _portrait = bmp;
        }

        bool startOpaque = existingMask?.StartOpaque ?? false;
        if (existingMask is not null)
        {
            _shapes.AddRange(existingMask.Shapes);
            _invertBox.IsChecked = existingMask.Invert;
            _featherSlider.Value = existingMask.FeatherPx;
        }
        _startOpaqueBox.IsChecked = startOpaque;
        Background = Brush.Parse("#0d0f13");

        _toolBox.ItemsSource = new[]
        {
            I18n.T(english, "钢笔添加", "Pen Add"),
            I18n.T(english, "调整锚点/手柄", "Edit Handles")
        };
        _opBox.ItemsSource = new[]
        {
            I18n.T(english, "相加 (Add)", "Add"),
            I18n.T(english, "减去 (Subtract)", "Subtract"),
            I18n.T(english, "交集 (Intersect)", "Intersect"),
            I18n.T(english, "排除 (Exclude)", "Exclude")
        };
        _viewBox.ItemsSource = new[]
        {
            I18n.T(english, "红膜叠加", "Red Overlay"),
            I18n.T(english, "仅主体人物", "Subject Only"),
            I18n.T(english, "仅背景区域", "Background Only")
        };
        _startOpaqueBox.Content = I18n.T(english, "默认全显底板", "Start Opaque");
        _startOpaqueBox.Foreground = Brush.Parse("#e6ebf3");
        _invertBox.Content = I18n.T(english, "反相蒙版", "Invert Mask");
        _invertBox.Foreground = Brush.Parse("#e6ebf3");

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(14) };
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var closeLoopBtn = new Button { Content = I18n.T(english, "闭合路径", "Close Path"), Margin = new Thickness(0, 0, 6, 4) };
        var undoBtn = new Button { Content = I18n.T(english, "撤销", "Undo"), Margin = new Thickness(0, 0, 6, 4) };
        var redoBtn = new Button { Content = I18n.T(english, "重做", "Redo"), Margin = new Thickness(0, 0, 6, 4) };
        var clearBtn = new Button { Content = I18n.T(english, "清空全部", "Clear All"), Margin = new Thickness(0, 0, 6, 4) };
        var applyBtn = new Button { Content = I18n.T(english, "应用至主画布", "Apply Mask"), Background = Brush.Parse("#0eb1f4"), Foreground = Brush.Parse("#111318"), Margin = new Thickness(0, 0, 0, 4) };

        _toolBox.Margin = new Thickness(0, 0, 6, 4);
        _opBox.Margin = new Thickness(0, 0, 6, 4);
        _viewBox.Margin = new Thickness(0, 0, 6, 4);
        _startOpaqueBox.Margin = new Thickness(0, 0, 8, 4);
        _invertBox.Margin = new Thickness(0, 0, 8, 4);
        _featherSlider.Width = 96;
        _featherSlider.Margin = new Thickness(4, 0, 8, 4);

        bar.Children.Add(_toolBox);
        bar.Children.Add(_opBox);
        bar.Children.Add(_viewBox);
        bar.Children.Add(_startOpaqueBox);
        bar.Children.Add(_invertBox);
        bar.Children.Add(new TextBlock { Text = I18n.T(english, "羽化:", "Feather:"), VerticalAlignment = VerticalAlignment.Center, Foreground = Brush.Parse("#9ba6b7"), Margin = new Thickness(0, 0, 0, 4) });
        var featherBox = UiTheme.CreateEditableSliderBox(_featherSlider, v => $"{Math.Round(v):0}px", displayScale: 1.0, width: 46, fontSize: 11);
        featherBox.Background = Brush.Parse("#1e2430");
        featherBox.Foreground = Brushes.White;
        featherBox.BorderBrush = Brush.Parse("#364156");
        featherBox.Margin = new Thickness(4, 0, 2, 4);
        bar.Children.Add(featherBox);
        bar.Children.Add(_featherSlider);
        bar.Children.Add(closeLoopBtn);
        bar.Children.Add(undoBtn);
        bar.Children.Add(redoBtn);
        bar.Children.Add(clearBtn);
        bar.Children.Add(applyBtn);
        root.Children.Add(bar);

        var frame = new Border
        {
            Background = Brush.Parse("#1e2430"),
            BorderBrush = Brush.Parse("#313c4b"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Child = _canvasImage
        };
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);

        _hint.Margin = new Thickness(4, 10, 4, 0);
        _hint.Text = I18n.T(english,
            "左键添加锚点 · 至少 3 点后点「闭合路径」提交 · 右键撤回草稿点 · 预览与成品共用同一份 StartOpaque / Invert / Feather Alpha 合成",
            "Left-click adds anchor · Close Path (>=3 pts) · Right-click pops point · Preview matches final alpha compositing 1:1");
        Grid.SetRow(_hint, 2);
        root.Children.Add(_hint);
        Content = root;

        _canvasImage.PointerPressed += (_, e) =>
        {
            var p = e.GetPosition(_canvasImage);
            var prop = e.GetCurrentPoint(_canvasImage).Properties;
            if (prop.IsRightButtonPressed)
            {
                if (_currentPoints.Count > 0)
                {
                    PushUndo();
                    _currentPoints.RemoveAt(_currentPoints.Count - 1);
                    SyncLastState();
                    Redraw();
                }
                return;
            }
            if (!prop.IsLeftButtonPressed) return;
            var docPt = MapToDoc(p, _canvasImage.Bounds.Size);
            if (docPt is null) return;
            if (_toolBox.SelectedIndex == 1)
            {
                bool shift = e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Shift);
                _dragTarget = HitTest(docPt.Value, shift);
                if (_dragTarget is not null)
                {
                    _dragStartDoc = docPt.Value;
                    _dragMoved = false;
                    e.Pointer.Capture(_canvasImage);
                }
                return;
            }
            PushUndo();
            _currentPoints.Add(new MaskAnchor(docPt.Value.X, docPt.Value.Y, docPt.Value.X, docPt.Value.Y, docPt.Value.X, docPt.Value.Y));
            SyncLastState();
            Redraw();
        };

        _canvasImage.PointerMoved += (_, e) =>
        {
            if (_dragTarget is null) return;
            var docPt = MapToDoc(e.GetPosition(_canvasImage), _canvasImage.Bounds.Size);
            if (docPt is null) return;
            if (!_dragMoved)
            {
                if (Dist2(_dragStartDoc.X, _dragStartDoc.Y, docPt.Value.X, docPt.Value.Y) < 0.25f)
                    return;
                PushUndo();
                _dragMoved = true;
            }
            ApplyDrag(_dragTarget.Value, docPt.Value);
            Redraw();
        };
        _canvasImage.PointerReleased += (_, e) =>
        {
            if (_dragTarget is null) return;
            _dragTarget = null;
            e.Pointer.Capture(null);
            SyncLastState();
        };
        _canvasImage.PointerCaptureLost += (_, _) =>
        {
            if (_dragTarget is null) return;
            _dragTarget = null;
            SyncLastState();
        };

        closeLoopBtn.Click += (_, _) =>
        {
            if (_currentPoints.Count < 3) return;
            PushUndo();
            var op = _opBox.SelectedIndex switch
            {
                1 => PortraitMaskOperation.Subtract,
                2 => PortraitMaskOperation.Intersect,
                3 => PortraitMaskOperation.Exclude,
                _ => PortraitMaskOperation.Add
            };
            _shapes.Add(new PortraitMaskShape(op, true, _currentPoints.ToArray()));
            _currentPoints.Clear();
            SyncLastState();
            Redraw();
        };
        undoBtn.Click += (_, _) =>
        {
            if (_undo.Count == 0) return;
            _redo.Push(CaptureState());
            RestoreState(_undo.Pop());
            Redraw();
        };
        redoBtn.Click += (_, _) =>
        {
            if (_redo.Count == 0) return;
            _undo.Push(CaptureState());
            RestoreState(_redo.Pop());
            Redraw();
        };
        clearBtn.Click += (_, _) =>
        {
            if (_shapes.Count == 0 && _currentPoints.Count == 0) return;
            PushUndo();
            _shapes.Clear();
            _currentPoints.Clear();
            SyncLastState();
            Redraw();
        };
        applyBtn.Click += (_, _) =>
        {
            bool startOp = _startOpaqueBox.IsChecked == true;
            bool inv = _invertBox.IsChecked == true;
            bool enabled = _shapes.Count > 0 || inv;
            ResultMask = enabled
                ? new PortraitMask(_shapes.ToArray(), StartOpaque: startOp, Invert: inv, FeatherPx: (float)_featherSlider.Value)
                : null;
            MaskApplied?.Invoke(ResultMask);
        };

        _lastState = CaptureState();
        _toolBox.SelectionChanged += (_, _) => Redraw();
        _viewBox.SelectionChanged += (_, _) => Redraw();
        _startOpaqueBox.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressHistory)
            {
                _undo.Push(_lastState);
                _redo.Clear();
            }
            SyncLastState();
            Redraw();
        };
        _invertBox.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressHistory)
            {
                _undo.Push(_lastState);
                _redo.Clear();
            }
            SyncLastState();
            Redraw();
        };
        _featherSlider.PointerPressed += (_, _) =>
        {
            if (!_featherGestureActive)
            {
                _featherGestureActive = true;
                _undo.Push(_lastState);
                _redo.Clear();
            }
        };
        _featherSlider.PointerReleased += (_, _) => { _featherGestureActive = false; SyncLastState(); };
        _featherSlider.PointerCaptureLost += (_, _) => { _featherGestureActive = false; SyncLastState(); };
        _featherSlider.ValueChanged += (_, _) =>
        {
            if (!_suppressHistory && !_featherGestureActive)
            {
                _undo.Push(_lastState);
                _redo.Clear();
            }
            SyncLastState();
            Redraw();
        };
        AttachedToVisualTree += (_, _) => Redraw();
        DetachedFromVisualTree += (_, _) => { _canvasImage.Source = null; _bitmap?.Dispose(); _bitmap = null; };
    }

    public void DisposePortrait()
    {
        _canvasImage.Source = null;
        _bitmap?.Dispose(); _bitmap = null;
        _portrait?.Dispose();
    }

    private CutoutState CaptureState() =>
        new(_shapes.ToArray(), _currentPoints.ToArray(), _startOpaqueBox.IsChecked == true, _invertBox.IsChecked == true, (float)_featherSlider.Value);

    private void SyncLastState() => _lastState = CaptureState();

    private void RestoreState(CutoutState s)
    {
        _suppressHistory = true;
        try
        {
            _shapes.Clear();
            _shapes.AddRange(s.Shapes);
            _currentPoints.Clear();
            _currentPoints.AddRange(s.Draft);
            _startOpaqueBox.IsChecked = s.StartOpaque;
            _invertBox.IsChecked = s.Invert;
            _featherSlider.Value = s.FeatherPx;
            SyncLastState();
        }
        finally
        {
            _suppressHistory = false;
        }
    }

    private void PushUndo()
    {
        _undo.Push(CaptureState());
        _redo.Clear();
    }

    private SKPoint? MapToDoc(Point uiPoint, Size imgSize)
    {
        if (imgSize.Width <= 1 || imgSize.Height <= 1 || _previewW <= 0 || _previewH <= 0 || _docDrawW <= 0 || _docDrawH <= 0)
            return null;
        // Invert using the actual rendered bitmap dimensions (_previewW x _previewH) and exclude any padding outside _docDrawW x _docDrawH.
        float fit = (float)Math.Min(imgSize.Width / _previewW, imgSize.Height / _previewH);
        float drawW = _previewW * fit, drawH = _previewH * fit;
        float ox = ((float)imgSize.Width - drawW) * 0.5f;
        float oy = ((float)imgSize.Height - drawH) * 0.5f;
        float validW = _docDrawW * fit;
        float validH = _docDrawH * fit;
        if (uiPoint.X < ox || uiPoint.X > ox + validW || uiPoint.Y < oy || uiPoint.Y > oy + validH)
            return null;
        float px = ((float)uiPoint.X - ox) / fit;
        float py = ((float)uiPoint.Y - oy) / fit;
        return new SKPoint(Math.Clamp(px / _previewScale, 0f, _docW), Math.Clamp(py / _previewScale, 0f, _docH));
    }

    private static void ApplyAlphaLevels(SKBitmap bitmap, int black, int white, float gamma)
    {
        int b = Math.Clamp(black, 0, 254);
        int w = Math.Clamp(white, b + 1, 255);
        double invGamma = 1.0 / Math.Max(0.05, gamma);
        Span<byte> lut = stackalloc byte[256];
        for (int i = 0; i < lut.Length; i++)
        {
            double normalized = Math.Clamp((i - b) / (double)(w - b), 0.0, 1.0);
            lut[i] = (byte)Math.Floor(Math.Pow(normalized, invGamma) * 255.0 + 0.5);
        }
        var pixels = bitmap.GetPixelSpan();
        var writable = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length);
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                int ai = y * bitmap.RowBytes + x * 4 + 3;
                writable[ai] = lut[writable[ai]];
            }
        bitmap.NotifyPixelsChanged();
    }

    private SKBitmap BuildAlphaMask(int pw, int ph, float scale)
    {
        var info = new SKImageInfo(pw, ph, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var surface = SKSurface.Create(info);
        var c = surface.Canvas;
        c.Clear(_startOpaqueBox.IsChecked == true ? SKColors.White : SKColors.Transparent);

        c.Save();
        c.Scale(scale, scale);
        foreach (var shape in _shapes)
        {
            if (!shape.Closed || shape.Points.Count < 3) continue;
            using var path = new SKPath();
            path.MoveTo(shape.Points[0].X, shape.Points[0].Y);
            for (int i = 0; i < shape.Points.Count; i++)
            {
                var pt = shape.Points[i];
                var next = shape.Points[(i + 1) % shape.Points.Count];
                path.CubicTo(pt.OutX, pt.OutY, next.InX, next.InY, next.X, next.Y);
            }
            path.Close();

            using var elementSurf = SKSurface.Create(info);
            var ec = elementSurf.Canvas;
            ec.Clear(SKColors.Transparent);
            ec.Scale(scale, scale);
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
            ec.DrawPath(path, white);
            using var elementImg = elementSurf.Snapshot();

            using var combine = new SKPaint
            {
                BlendMode = shape.Operation switch
                {
                    PortraitMaskOperation.Subtract => SKBlendMode.DstOut,
                    PortraitMaskOperation.Intersect => SKBlendMode.DstIn,
                    PortraitMaskOperation.Exclude => SKBlendMode.Xor,
                    _ => SKBlendMode.SrcOver
                }
            };
            c.Restore();
            c.DrawImage(elementImg, 0, 0, combine);
            c.Save();
            c.Scale(scale, scale);
        }
        c.Restore();

        if (_invertBox.IsChecked == true)
        {
            using var xor = new SKPaint { Color = SKColors.White, BlendMode = SKBlendMode.Xor };
            c.DrawRect(0, 0, pw, ph, xor);
        }

        using var rawSnap = surface.Snapshot();
        float feather = Math.Clamp((float)_featherSlider.Value, 0f, 30f) * scale;
        if (feather > 0.1f)
        {
            using var finalSurf = SKSurface.Create(info);
            var fc = finalSurf.Canvas;
            fc.Clear(SKColors.Transparent);
            using var blur = SKImageFilter.CreateBlur(feather, feather);
            using var bp = new SKPaint { ImageFilter = blur };
            fc.DrawImage(rawSnap, 0, 0, bp);
            using var blurredSnap = finalSurf.Snapshot();
            return SKBitmap.FromImage(blurredSnap);
        }
        return SKBitmap.FromImage(rawSnap);
    }

    private void Redraw()
    {
        const int maxDim = 900;
        _previewScale = Math.Min(1f, (float)maxDim / Math.Max(_docW, _docH));
        _docDrawW = Math.Max(1f, _docW * _previewScale);
        _docDrawH = Math.Max(1f, _docH * _previewScale);
        _previewW = Math.Max(1, (int)MathF.Ceiling(_docDrawW));
        _previewH = Math.Max(1, (int)MathF.Ceiling(_docDrawH));

        using var surface = SKSurface.Create(new SKImageInfo(_previewW, _previewH, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var c = surface.Canvas;
        c.Clear(new SKColor(28, 32, 42));
        using (var light = new SKPaint { Color = new SKColor(40, 46, 58) })
        {
            for (int y = 0; y < _previewH; y += 20)
                for (int x = (y / 20 % 2) * 20; x < _previewW; x += 40)
                    c.DrawRect(x, y, 20, 20, light);
        }

        using var maskBmp = BuildAlphaMask(_previewW, _previewH, _previewScale);
        int viewMode = _viewBox.SelectedIndex;

        if (_portrait is not null)
        {
            var (dx, dy, dw, dh) = PortraitPlacement.ComputeRect(
                _templateId, _docW, _docH, _portrait.Width, _portrait.Height,
                _portraitScale, _portraitX, _portraitY);
            var dst = SKRect.Create(dx * _previewScale, dy * _previewScale, dw * _previewScale, dh * _previewScale);

            if (viewMode == 0) // Red overlay showing kept mask region
            {
                c.DrawBitmap(_portrait, dst);
                using var redOverlay = new SKBitmap(_previewW, _previewH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using (var rc = new SKCanvas(redOverlay))
                {
                    rc.Clear(new SKColor(255, 64, 96, 100));
                    using var clip = new SKPaint { BlendMode = SKBlendMode.DstIn };
                    rc.DrawBitmap(maskBmp, 0, 0, clip);
                }
                c.DrawBitmap(redOverlay, 0, 0);
            }
            else
            {
                using var masked = new SKBitmap(_previewW, _previewH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using (var mc = new SKCanvas(masked))
                {
                    mc.Clear(SKColors.Transparent);
                    mc.DrawBitmap(_portrait, dst);
                    using var clip = new SKPaint { BlendMode = viewMode == 1 ? SKBlendMode.DstIn : SKBlendMode.DstOut };
                    mc.DrawBitmap(maskBmp, 0, 0, clip);
                }
                c.DrawBitmap(masked, 0, 0);
            }
        }

        c.Save();
        c.Scale(_previewScale, _previewScale);
        using (var stroke = new SKPaint { Style = SKPaintStyle.Stroke, Color = new SKColor(14, 177, 244), StrokeWidth = 2f / _previewScale, IsAntialias = true })
        {
            foreach (var shape in _shapes)
            {
                if (!shape.Closed || shape.Points.Count < 3) continue;
                using var path = new SKPath();
                path.MoveTo(shape.Points[0].X, shape.Points[0].Y);
                for (int i = 0; i < shape.Points.Count; i++)
                {
                    var pt = shape.Points[i];
                    var next = shape.Points[(i + 1) % shape.Points.Count];
                    path.CubicTo(pt.OutX, pt.OutY, next.InX, next.InY, next.X, next.Y);
                }
                path.Close();
                c.DrawPath(path, stroke);
            }
        }
        if (_currentPoints.Count > 0)
        {
            using var line = new SKPaint { Style = SKPaintStyle.Stroke, Color = SKColors.Yellow, StrokeWidth = 2f / _previewScale, IsAntialias = true };
            using var dot = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var path = new SKPath();
            path.MoveTo(_currentPoints[0].X, _currentPoints[0].Y);
            for (int i = 0; i < _currentPoints.Count - 1; i++)
            {
                var p0 = _currentPoints[i];
                var p1 = _currentPoints[i + 1];
                path.CubicTo(p0.OutX, p0.OutY, p1.InX, p1.InY, p1.X, p1.Y);
            }
            c.DrawPath(path, line);
            foreach (var pt in _currentPoints)
                c.DrawCircle(pt.X, pt.Y, 5f / _previewScale, dot);
        }
        c.Restore();

        // Draw Bezier control handles in Edit Handles mode for easy curving.
        if (_toolBox.SelectedIndex == 1)
        {
            c.Save();
            c.Scale(_previewScale, _previewScale);
            using var hLine = new SKPaint { Style = SKPaintStyle.Stroke, Color = new SKColor(14, 177, 244, 180), StrokeWidth = 1.5f / _previewScale, IsAntialias = true };
            using var hDot = new SKPaint { Color = SKColors.Cyan, IsAntialias = true };
            using var aDot = new SKPaint { Color = SKColors.White, IsAntialias = true };
            void DrawAnchors(IReadOnlyList<MaskAnchor> pts)
            {
                foreach (var pt in pts)
                {
                    c.DrawLine(pt.InX, pt.InY, pt.X, pt.Y, hLine);
                    c.DrawLine(pt.OutX, pt.OutY, pt.X, pt.Y, hLine);
                    c.DrawCircle(pt.InX, pt.InY, 4.5f / _previewScale, hDot);
                    c.DrawCircle(pt.OutX, pt.OutY, 4.5f / _previewScale, hDot);
                    c.DrawCircle(pt.X, pt.Y, 5.5f / _previewScale, aDot);
                }
            }
            foreach (var shape in _shapes) DrawAnchors(shape.Points);
            DrawAnchors(_currentPoints);
            c.Restore();
        }

        using var snap = surface.Snapshot();
        using var read = SKBitmap.FromImage(snap);
        _canvasImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = new WriteableBitmap(new PixelSize(read.Width, read.Height), new global::Avalonia.Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using (var lk = _bitmap.Lock())
        {
            var bytes = read.Bytes;
            int stride = read.Width * 4;
            for (int y = 0; y < read.Height; y++)
                Marshal.Copy(bytes, y * stride, lk.Address + y * lk.RowBytes, stride);
        }
        _canvasImage.Source = _bitmap;
    }

    private (int ShapeIdx, int PointIdx, int Part)? HitTest(SKPoint pt, bool pullHandles)
    {
        float tol = 14f / Math.Max(0.05f, _previewScale);
        float tol2 = tol * tol;
        (int, int, int)? Check(IReadOnlyList<MaskAnchor> pts, int sIdx)
        {
            // Prefer anchor when handles coincide (Shift+drag pulls symmetric handles out); otherwise pick closest.
            float bestD2 = tol2;
            (int, int, int)? best = null;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                float dA = Dist2(pt.X, pt.Y, a.X, a.Y);
                if (dA <= bestD2) { bestD2 = dA; best = (sIdx, i, pullHandles ? 3 : 0); }
                if (!pullHandles && Dist2(a.X, a.Y, a.InX, a.InY) > 4f)
                {
                    float dIn = Dist2(pt.X, pt.Y, a.InX, a.InY);
                    if (dIn < bestD2) { bestD2 = dIn; best = (sIdx, i, 1); }
                }
                if (!pullHandles && Dist2(a.X, a.Y, a.OutX, a.OutY) > 4f)
                {
                    float dOut = Dist2(pt.X, pt.Y, a.OutX, a.OutY);
                    if (dOut < bestD2) { bestD2 = dOut; best = (sIdx, i, 2); }
                }
            }
            return best;
        }
        var draftHit = Check(_currentPoints, -1);
        if (draftHit is not null) return draftHit;
        for (int s = _shapes.Count - 1; s >= 0; s--)
        {
            var hit = Check(_shapes[s].Points, s);
            if (hit is not null) return hit;
        }
        return null;
    }

    private void ApplyDrag((int ShapeIdx, int PointIdx, int Part) target, SKPoint pt)
    {
        if (target.ShapeIdx == -1)
        {
            if (target.PointIdx < 0 || target.PointIdx >= _currentPoints.Count) return;
            _currentPoints[target.PointIdx] = UpdateAnchor(_currentPoints[target.PointIdx], target.Part, pt);
            return;
        }
        if (target.ShapeIdx < 0 || target.ShapeIdx >= _shapes.Count) return;
        var shape = _shapes[target.ShapeIdx];
        var list = shape.Points.ToArray();
        if (target.PointIdx < 0 || target.PointIdx >= list.Length) return;
        list[target.PointIdx] = UpdateAnchor(list[target.PointIdx], target.Part, pt);
        _shapes[target.ShapeIdx] = shape with { Points = list };
    }

    private static MaskAnchor UpdateAnchor(MaskAnchor a, int part, SKPoint pt)
    {
        if (part == 0)
        {
            float dx = pt.X - a.X, dy = pt.Y - a.Y;
            return new MaskAnchor(pt.X, pt.Y, a.InX + dx, a.InY + dy, a.OutX + dx, a.OutY + dy);
        }
        if (part == 3)
        {
            // Symmetric Bezier handle pull from anchor (Shift + drag).
            float dx = pt.X - a.X, dy = pt.Y - a.Y;
            return new MaskAnchor(a.X, a.Y, a.X - dx, a.Y - dy, pt.X, pt.Y);
        }
        if (part == 1) return a with { InX = pt.X, InY = pt.Y };
        return a with { OutX = pt.X, OutY = pt.Y };
    }

    private static float Dist2(float x1, float y1, float x2, float y2) => (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);
}
