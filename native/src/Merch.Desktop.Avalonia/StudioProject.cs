using System.Collections.Immutable;
using Merch.Core;
using Merch.Rendering;

namespace Merch.Desktop.Avalonia;

internal sealed record DraftPage(string Name, CutoutEditState State, EditorView View, bool Replacement,
    double Zoom, double CameraX, double CameraY, double Width, double Height, bool Fit,
    float Rotation = 0, bool FlipH = false, bool FlipV = false);
internal sealed record StudioPages(DraftPage? Original, DraftPage Current);

internal sealed partial class CutoutCanvasControl
{
    internal CutoutEditState EditSnapshot() => Capture();
    internal bool EditingGesture => _pointer != null || _sliderStart != null;
    internal DraftPage CapturePage(string name, bool replaced)
    {
        var (x, y, scale) = IsCropping ? _beforeCrop : (CamX, CamY, CamScale);
        return new(name, Capture(), EnvironmentState(), replaced, scale, x, y, _viewport.Width, _viewport.Height,
            IsCropping ? _fitBeforeCrop : _autoFit, Rotation, FlipH, FlipV);
    }

    internal void RestorePage(DraftPage page)
    {
        UseEnvironment(page.View);
        if (page.Replacement) (Rotation, FlipH, FlipV) = (page.Rotation, page.FlipH, page.FlipV);
        Restore(page.State);
        _autoFit = page.Fit;
        _fit = false;
        CamScale = page.Zoom;
        if (_viewport.Width <= 1) _viewport = new(page.Width, page.Height);
        CamX = page.CameraX + (_viewport.Width - page.Width) / 2;
        CamY = page.CameraY + (_viewport.Height - page.Height) / 2;
        if (page.Fit) FitViewport();
        CameraUpdated();
    }
}

internal sealed partial class CutoutStudioView
{
    internal Task InitialLoad { get; private set; } = Task.CompletedTask;
    internal event Action? Edited;
    internal bool CanSnapshot => !IsBusy && !_canvas.EditingGesture;
    internal StudioPages? CapturePages(Dictionary<string, ImmutableMediaBytes> images)
    {
        if (!HasSource()) return null;
        DraftPage? original = null;
        if (_original is { } a)
        {
            original = a.Canvas.CapturePage(a.Name, a.WasReplaced);
            if (a.WasReplaced) images["original"] = a.Bytes;
        }
        if (_sourceReplaced) images["trial"] = _fullSourceBytes;
        return new(original, _canvas.CapturePage(_fileName, _sourceReplaced));
    }

    internal async Task RestorePagesAsync(StudioPages pages, Dictionary<string, ImmutableMediaBytes> assets)
    {
        await InitialLoad;
        if (_disposed || InitialLoadFailed) throw new InvalidDataException("Unable to restore Studio image.");
        SetBusy(true);
        try
        {
            if (pages.Original is { } original)
            {
                await LoadPage(original, "original");
                _original = new(_canvas, _fileName, _fullSourcePath, _fullSourceBytes, _fullSourceApplyLevels,
                    _sourceReplaced, AspectX, AspectY);
                SwitchCanvas(new(_docW, _docH, ComputePlacement) { ClipToBounds = true, Focusable = true });
                WireCanvas();
            }
            await LoadPage(pages.Current, "trial");
            BuildLayout();
        }
        finally { SetBusy(false); }

        async Task LoadPage(DraftPage page, string key)
        {
            if (page.Replacement)
            {
                var bytes = assets[key];
                var img = await Task.Run(() =>
                {
                    using var stream = bytes.OpenReadStream();
                    var decoded = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(stream, InteractiveProxyMaxEdge, "Invalid project image.");
                    return (Mips: CutoutCanvasControl.BuildMipPyramid(decoded.Bitmap), decoded.NaturalWidth, decoded.NaturalHeight);
                });
                if (_disposed) { DisposeBitmaps(img.Mips); throw new OperationCanceledException(); }
                _fullSourcePath = null;
                _fullSourceBytes = bytes;
                _fullSourceApplyLevels = false;
                ReplaceSourceWithMips(img.Mips, img.NaturalWidth, img.NaturalHeight);
            }
            _fileName = Path.GetFileName(page.Name);
            _canvas.RestorePage(page);
        }
    }
}
