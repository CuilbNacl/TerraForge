using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using HarfBuzzSharp;
using SkiaSharp;

namespace Merch.Rendering.Fonts;

// The pinned managed bindings do not expose design coordinates or variable glyph outlines.
// These exports belong to the same HarfBuzz native asset used by HarfBuzzSharp.Font.
internal sealed class HarfBuzzOutlines : IDisposable
{
    private const string Library = "libHarfBuzzSharp";
    private IntPtr _functions;

    internal HarfBuzzOutlines()
    {
        _functions = hb_draw_funcs_create();
        try
        {
            hb_draw_funcs_set_move_to_func(_functions, Move, IntPtr.Zero, IntPtr.Zero);
            hb_draw_funcs_set_line_to_func(_functions, Line, IntPtr.Zero, IntPtr.Zero);
            hb_draw_funcs_set_quadratic_to_func(_functions, Quadratic, IntPtr.Zero, IntPtr.Zero);
            hb_draw_funcs_set_cubic_to_func(_functions, Cubic, IntPtr.Zero, IntPtr.Zero);
            hb_draw_funcs_set_close_path_func(_functions, Close, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Variation(uint Tag, float Value);

    internal static void SetAxes(Font font, IReadOnlyList<FontAxisValue> axes)
    {
        var variations = axes.Select(a => new Variation(
            BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(a.Tag)), a.Value)).ToArray();
        hb_font_set_variations(font.Handle, variations, (uint)variations.Length);
    }

    internal SKPath Extract(Font font, uint glyph)
    {
        var path = new SKPath();
        var handle = GCHandle.Alloc(path);
        try
        {
            hb_font_draw_glyph(font.Handle, glyph, _functions, GCHandle.ToIntPtr(handle));
            return path;
        }
        catch
        {
            path.Dispose();
            throw;
        }
        finally
        {
            handle.Free();
        }
    }

    public void Dispose()
    {
        var funcs = Interlocked.Exchange(ref _functions, IntPtr.Zero);
        if (funcs != IntPtr.Zero)
            hb_draw_funcs_destroy(funcs);
    }

    private static SKPath PathOf(IntPtr data) => (SKPath)GCHandle.FromIntPtr(data).Target!;
    private static readonly PointCommand Move = (_, p, _, x, y, _) => PathOf(p).MoveTo(x / 64, -y / 64);
    private static readonly PointCommand Line = (_, p, _, x, y, _) => PathOf(p).LineTo(x / 64, -y / 64);
    private static readonly QuadCommand Quadratic = (_, p, _, a, b, x, y, _) =>
        PathOf(p).QuadTo(a / 64, -b / 64, x / 64, -y / 64);
    private static readonly CubicCommand Cubic = (_, p, _, a, b, c, d, x, y, _) =>
        PathOf(p).CubicTo(a / 64, -b / 64, c / 64, -d / 64, x / 64, -y / 64);
    private static readonly CloseCommand Close = (_, p, _, _) => PathOf(p).Close();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void PointCommand(IntPtr funcs, IntPtr data, IntPtr state, float x, float y, IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void QuadCommand(IntPtr funcs, IntPtr data, IntPtr state, float cx, float cy, float x, float y, IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CubicCommand(IntPtr funcs, IntPtr data, IntPtr state, float a, float b, float c, float d, float x, float y, IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CloseCommand(IntPtr funcs, IntPtr data, IntPtr state, IntPtr user);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_font_set_variations(IntPtr font, [In] Variation[] values, uint count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_font_draw_glyph(IntPtr font, uint glyph, IntPtr funcs, IntPtr data);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr hb_draw_funcs_create();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_draw_funcs_destroy(IntPtr funcs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_draw_funcs_set_move_to_func(IntPtr funcs, PointCommand callback, IntPtr user, IntPtr destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_draw_funcs_set_line_to_func(IntPtr funcs, PointCommand callback, IntPtr user, IntPtr destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_draw_funcs_set_quadratic_to_func(IntPtr funcs, QuadCommand callback, IntPtr user, IntPtr destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_draw_funcs_set_cubic_to_func(IntPtr funcs, CubicCommand callback, IntPtr user, IntPtr destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void hb_draw_funcs_set_close_path_func(IntPtr funcs, CloseCommand callback, IntPtr user, IntPtr destroy);
}
