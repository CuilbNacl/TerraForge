using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering;

/// <summary>
/// Thread-safe bounded LRU cache of decoded RGBA8888 unpremultiplied raster bitmaps.
/// Supports streaming row-by-row downsampling via SKCodec so 20000×20000 PNG/JPG files
/// decode directly into a crisp proxy (~16–36 MiB) without ever allocating 1.53 GiB!
/// </summary>
public sealed class BitmapDecodeCache : IDisposable
{
    private const int MaxEntries = 8;
    private const long MaxBytes = 320L * 1024 * 1024;
    private const long MaxFallbackDecodeBytes = 1900L * 1024 * 1024; // Safety guard against pathological bombs

    internal sealed class Entry
    {
        public required string Key { get; init; }
        public required SKBitmap Bitmap { get; init; }
        public required long Bytes { get; init; }
        public int Refs;
        public bool Evicted;
        public bool Disposed;
        public LinkedListNode<string>? Node;
    }

    public sealed class Lease : IDisposable
    {
        private readonly BitmapDecodeCache? _owner;
        private readonly Entry? _entry;
        private readonly SKBitmap? _standalone;
        private int _disposed;

        internal Lease(BitmapDecodeCache owner, Entry entry)
        {
            _owner = owner;
            _entry = entry;
            _standalone = null;
        }

        internal Lease(SKBitmap standalone)
        {
            _owner = null;
            _entry = null;
            _standalone = standalone;
        }

        public SKBitmap Bitmap => Volatile.Read(ref _disposed) != 0
            ? throw new ObjectDisposedException(nameof(Lease))
            : (_entry?.Bitmap ?? _standalone!);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            if (_entry is not null)
                _owner!.Release(_entry);
            else
                _standalone?.Dispose();
        }
    }

    private sealed class InflightLock
    {
        public readonly object Gate = new();
        public int Refs;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _map = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InflightLock> _inflightLocks = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private long _totalBytes;
    private bool _disposed;

    public Lease Decode(ReadOnlyMemory<byte> encoded, string errorMessage = "The image could not be decoded.",
        string? cacheKey = null, int maxEdge = 0)
    {
        int effectiveCap = maxEdge > 0 ? maxEdge : 0;
        string key = !string.IsNullOrEmpty(cacheKey)
            ? $"{cacheKey}:e{effectiveCap}"
            : $"{encoded.Length}:{Convert.ToHexString(SHA256.HashData(encoded.Span))}:e{effectiveCap}";

        if (TryGetCached(key, out var cached))
            return cached;

        var keyLock = AcquireInflightLock(key);
        try
        {
            lock (keyLock.Gate)
            {
                if (TryGetCached(key, out cached))
                    return cached;

                var bitmap = DecodeStreamBounded(new MemoryStream(encoded.ToArray(), writable: false), effectiveCap, errorMessage);
                return StoreAndLease(key, bitmap);
            }
        }
        finally
        {
            ReleaseInflightLock(key, keyLock);
        }
    }

    public Lease DecodeFile(string path, string cacheKey, int maxEdge = 0, string errorMessage = "The image could not be decoded.")
    {
        int effectiveCap = maxEdge > 0 ? maxEdge : 0;
        string key = $"{cacheKey}:e{effectiveCap}";

        if (TryGetCached(key, out var cached))
            return cached;

        var keyLock = AcquireInflightLock(key);
        try
        {
            lock (keyLock.Gate)
            {
                if (TryGetCached(key, out cached))
                    return cached;

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
                var bitmap = DecodeStreamBounded(fs, effectiveCap, errorMessage);
                return StoreAndLease(key, bitmap);
            }
        }
        finally
        {
            ReleaseInflightLock(key, keyLock);
        }
    }

    /// <summary>
    /// Decodes a portrait straight into an RGBA8888 unpremultiplied buffer capped at maxEdge,
    /// optionally applying Alpha Levels LUT (for instant GPU drag proxy in the UI).
    /// </summary>
    public Lease DecodeWithLevels(ReadOnlyMemory<byte> encoded, string? filePath, string? baseCacheKey, int maxEdge,
        bool applyLevels, int alphaBlack, int alphaWhite, float alphaGamma, string errorMessage = "The image could not be decoded.")
    {
        bool useFile = !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath);
        if (!applyLevels)
        {
            return useFile
                ? DecodeFile(filePath!, baseCacheKey ?? $"pf:{filePath}", maxEdge, errorMessage)
                : Decode(encoded, errorMessage, baseCacheKey, maxEdge);
        }

        string effectiveBase = !string.IsNullOrEmpty(baseCacheKey)
            ? baseCacheKey
            : (useFile ? $"pf:{filePath}" : $"{encoded.Length}:{Convert.ToHexString(SHA256.HashData(encoded.Span))}");
        int cap = maxEdge > 0 ? maxEdge : 0;
        int b = Math.Clamp(alphaBlack, 0, 254);
        int w = Math.Clamp(alphaWhite, b + 1, 255);
        float safeGamma = float.IsFinite(alphaGamma) ? Math.Clamp(alphaGamma, 0.05f, 5f) : 1f;
        int gMilli = (int)Math.Round(safeGamma * 1000f);
        float qGamma = gMilli / 1000f;
        string lvKey = $"{effectiveBase}:e{cap}:lv{b}_{w}_{gMilli}";

        if (TryGetCached(lvKey, out var cached))
            return cached;

        var keyLock = AcquireInflightLock(lvKey);
        try
        {
            lock (keyLock.Gate)
            {
                if (TryGetCached(lvKey, out cached))
                    return cached;

                using var rawLease = useFile
                    ? DecodeFile(filePath!, effectiveBase, cap, errorMessage)
                    : Decode(encoded, errorMessage, effectiveBase, cap);
                var copy = rawLease.Bitmap.Copy();
                ApplyAlphaLevelsLut(copy, b, w, qGamma);
                return StoreAndLease(lvKey, copy);
            }
        }
        finally
        {
            ReleaseInflightLock(lvKey, keyLock);
        }
    }

    public static RgbaBuffer BuildProxyRgba(string? filePath, ReadOnlyMemory<byte> bytes, int maxEdge,
        bool applyLevels = false, int alphaBlack = 175, int alphaWhite = 241, float alphaGamma = 1f)
    {
        using Stream stream = !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath)
            ? new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536)
            : new MemoryStream(bytes.ToArray(), writable: false);
        using var bmp = DecodeStreamBounded(stream, maxEdge, "The portrait proxy could not be decoded.");
        if (applyLevels)
            ApplyAlphaLevelsLut(bmp, alphaBlack, alphaWhite, alphaGamma);

        int w = bmp.Width, h = bmp.Height;
        var pixels = new byte[w * h * 4];
        var span = bmp.GetPixelSpan();
        int rowBytes = bmp.RowBytes;
        for (int y = 0; y < h; y++)
            span.Slice(y * rowBytes, w * 4).CopyTo(pixels.AsSpan(y * w * 4, w * 4));
        return new RgbaBuffer(w, h, pixels);
    }

    public static void ApplyAlphaLevelsLut(SKBitmap bitmap, int alphaBlack, int alphaWhite, float alphaGamma)
    {
        int black = Math.Clamp(alphaBlack, 0, 254);
        int white = Math.Clamp(alphaWhite, black + 1, 255);
        double gamma = 1 / Math.Max(0.05, alphaGamma);
        Span<byte> lut = stackalloc byte[256];
        for (int i = 0; i < lut.Length; i++)
        {
            double normalized = Math.Clamp((i - black) / (double)(white - black), 0, 1);
            lut[i] = (byte)Math.Floor(Math.Pow(normalized, gamma) * 255 + 0.5);
        }
        var pixels = bitmap.GetPixelSpan();
        var writable = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length);
        int w = bitmap.Width, h = bitmap.Height, stride = bitmap.RowBytes;
        for (int y = 0; y < h; y++)
        {
            int row = y * stride + 3;
            for (int x = 0; x < w; x++)
            {
                int idx = row + x * 4;
                writable[idx] = lut[writable[idx]];
            }
        }
        bitmap.NotifyPixelsChanged();
    }

    public static SKBitmap DecodeStreamBounded(Stream stream, int maxEdge, string errorMessage = "The image could not be decoded.")
    {
        // Fast low-memory streaming PNG path (20K PNG uses ~25 MiB instead of ~1.5 GiB!)
        if (maxEdge > 0 && PngStreamDownsampler.TryDecode(stream, maxEdge) is { } streamedPng)
            return streamedPng;

        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException(errorMessage);
        int srcW = codec.Info.Width;
        int srcH = codec.Info.Height;
        if (srcW <= 0 || srcH <= 0)
            throw new InvalidDataException(errorMessage);

        int maxDim = Math.Max(srcW, srcH);
        if (maxEdge <= 0 || maxDim <= maxEdge)
        {
            // Guard against corrupt/extreme sizes when maxEdge == 0
            long fullBytes = (long)srcW * srcH * 4;
            if (fullBytes > MaxFallbackDecodeBytes)
            {
                if (maxEdge <= 0)
                    throw new InvalidDataException($"Image exceeds full-resolution decode budget ({MaxFallbackDecodeBytes / (1024 * 1024)} MiB): {srcW}×{srcH}.");
                return DecodeDownsampled(codec, srcW, srcH, maxEdge, errorMessage);
            }

            var fullInfo = new SKImageInfo(srcW, srcH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var full = new SKBitmap(fullInfo);
            var res = codec.GetPixels(fullInfo, full.GetPixels());
            if (res != SKCodecResult.Success)
            {
                full.Dispose();
                throw new InvalidDataException($"{errorMessage} ({res})");
            }
            return full;
        }

        return DecodeDownsampled(codec, srcW, srcH, maxEdge, errorMessage);
    }

    private static SKBitmap DecodeDownsampled(SKCodec codec, int srcW, int srcH, int maxEdge, string errorMessage)
    {
        double scale = maxEdge / (double)Math.Max(srcW, srcH);
        int dstW = Math.Max(1, (int)Math.Round(srcW * scale));
        int dstH = Math.Max(1, (int)Math.Round(srcH * scale));

        // Fast path 1: native codec DCT/subsampling downscale (JPEG/WebP).
        var suggested = codec.GetScaledDimensions((float)scale);
        if (suggested.Width > 0 && suggested.Height > 0 && Math.Max(suggested.Width, suggested.Height) <= (int)(maxEdge * 1.35))
        {
            var scaledInfo = new SKImageInfo(suggested.Width, suggested.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var scaled = new SKBitmap(scaledInfo);
            var res = codec.GetPixels(scaledInfo, scaled.GetPixels());
            if (res == SKCodecResult.Success)
            {
                if (Math.Max(suggested.Width, suggested.Height) <= maxEdge)
                    return scaled;
                try
                {
                    return ResampleBitmap(scaled, dstW, dstH);
                }
                finally
                {
                    scaled.Dispose();
                }
            }
            scaled.Dispose();
        }

        // Fast path 2: streaming single-row scanline box-downsample (uses ~80 KiB row buffer for a 20000 px wide PNG!).
        var rowInfo = new SKImageInfo(srcW, srcH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var startRes = codec.StartScanlineDecode(rowInfo);
        if (startRes == SKCodecResult.Success)
        {
            try
            {
                return StreamBoxDownsample(codec, srcW, srcH, dstW, dstH);
            }
            catch
            {
                // Fall through to safe fallback if codec rejects incremental scanline read
            }
        }

        // Fallback (e.g. Adam7 interlaced PNG): decode once if within safety guard, downsample immediately, and free.
        long fullBytes = (long)srcW * srcH * 4;
        if (fullBytes > MaxFallbackDecodeBytes)
            throw new InvalidDataException($"Image exceeds safe decode budget: {srcW}×{srcH}.");

        var fullInfo = new SKImageInfo(srcW, srcH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var full = new SKBitmap(fullInfo);
        var fullRes = codec.GetPixels(fullInfo, full.GetPixels());
        if (fullRes != SKCodecResult.Success)
            throw new InvalidDataException($"{errorMessage} ({fullRes})");
        return ResampleBitmap(full, dstW, dstH);
    }

    private static SKBitmap StreamBoxDownsample(SKCodec codec, int srcW, int srcH, int dstW, int dstH)
    {
        long rowBytesLong = (long)srcW * 4;
        if (rowBytesLong <= 0 || rowBytesLong > 256L * 1024 * 1024)
            throw new InvalidDataException($"Image row exceeds safe decode budget: {srcW}px wide.");
        var rowBytes = (int)rowBytesLong;
        var rowBuf = new byte[rowBytes];
        // Accumulate premultiplied RGB + straight alpha sums in ulong to prevent overflow on 20K->1px downsamples.
        var accR = new ulong[dstW];
        var accG = new ulong[dstW];
        var accB = new ulong[dstW];
        var accA = new ulong[dstW];
        var accCount = new ulong[dstW];

        // Precompute source X -> target X bucket
        var xMap = new int[srcW];
        for (int x = 0; x < srcW; x++)
            xMap[x] = (int)((long)x * dstW / srcW);

        var dst = new SKBitmap(new SKImageInfo(dstW, dstH, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bool ok = false;
        try
        {
            var dstSpan = dst.GetPixelSpan();
            var dstWrite = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(dstSpan), dstSpan.Length);
            int dstStride = dst.RowBytes;
            int curDstY = 0;

            void FlushRow(int dy, Span<byte> outSpan)
            {
                int outOff = dy * dstStride;
                for (int dx = 0; dx < dstW; dx++)
                {
                    ulong cnt = accCount[dx];
                    if (cnt == 0) continue;
                    ulong sumA = accA[dx];
                    byte a = (byte)Math.Min(255ul, (sumA + (cnt >> 1)) / cnt);
                    if (sumA > 0)
                    {
                        outSpan[outOff + dx * 4] = (byte)Math.Min(255ul, (accR[dx] + (sumA >> 1)) / sumA);
                        outSpan[outOff + dx * 4 + 1] = (byte)Math.Min(255ul, (accG[dx] + (sumA >> 1)) / sumA);
                        outSpan[outOff + dx * 4 + 2] = (byte)Math.Min(255ul, (accB[dx] + (sumA >> 1)) / sumA);
                    }
                    outSpan[outOff + dx * 4 + 3] = a;
                }
                Array.Clear(accR);
                Array.Clear(accG);
                Array.Clear(accB);
                Array.Clear(accA);
                Array.Clear(accCount);
            }

            var pinned = GCHandle.Alloc(rowBuf, GCHandleType.Pinned);
            try
            {
                IntPtr rowPtr = pinned.AddrOfPinnedObject();
                bool topDown = codec.ScanlineOrder == SKCodecScanlineOrder.TopDown;
                if (!topDown)
                    throw new NotSupportedException("Non-top-down scanline order requires full-frame fallback.");

                for (int sy = 0; sy < srcH; sy++)
                {
                    int read = codec.GetScanlines(rowPtr, 1, rowBytes);
                    if (read <= 0)
                        throw new InvalidDataException($"Scanline decode ended early at row {sy}/{srcH}.");

                    int dy = (int)((long)sy * dstH / srcH);
                    if (dy != curDstY)
                    {
                        FlushRow(curDstY, dstWrite);
                        curDstY = dy;
                    }

                    int off = 0;
                    for (int sx = 0; sx < srcW; sx++, off += 4)
                    {
                        int dx = xMap[sx];
                        ulong a = rowBuf[off + 3];
                        accA[dx] += a;
                        accCount[dx]++;
                        if (a > 0)
                        {
                            accR[dx] += rowBuf[off] * a;
                            accG[dx] += rowBuf[off + 1] * a;
                            accB[dx] += rowBuf[off + 2] * a;
                        }
                    }
                }
                FlushRow(Math.Min(curDstY, dstH - 1), dstWrite);
            }
            finally
            {
                pinned.Free();
            }

            dst.NotifyPixelsChanged();
            ok = true;
            return dst;
        }
        finally
        {
            if (!ok) dst.Dispose();
        }
    }

    private static SKBitmap ResampleBitmap(SKBitmap src, int dstW, int dstH)
    {
        var info = new SKImageInfo(dstW, dstH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var dst = new SKBitmap(info);
        if (!src.ScalePixels(dst, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
        {
            using var canvas = new SKCanvas(dst);
            canvas.Clear(SKColors.Transparent);
            using var img = SKImage.FromBitmap(src);
            canvas.DrawImage(img, SKRect.Create(dstW, dstH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        return dst;
    }

    private bool TryGetCached(string key, out Lease lease)
    {
        lock (_gate)
        {
            if (!_disposed && _map.TryGetValue(key, out var existing))
            {
                existing.Refs++;
                Touch(existing);
                lease = new Lease(this, existing);
                return true;
            }
        }
        lease = null!;
        return false;
    }

    private InflightLock AcquireInflightLock(string key)
    {
        lock (_gate)
        {
            if (!_inflightLocks.TryGetValue(key, out var obj))
            {
                obj = new InflightLock();
                _inflightLocks[key] = obj;
            }
            obj.Refs++;
            return obj;
        }
    }

    private void ReleaseInflightLock(string key, InflightLock obj)
    {
        lock (_gate)
        {
            obj.Refs--;
            if (obj.Refs <= 0 && _inflightLocks.TryGetValue(key, out var cur) && ReferenceEquals(cur, obj))
                _inflightLocks.Remove(key);
        }
    }

    private Lease StoreAndLease(string key, SKBitmap bitmap)
    {
        long bytes = (long)bitmap.RowBytes * bitmap.Height;
        lock (_gate)
        {
            if (_disposed || bytes > MaxBytes)
                return new Lease(bitmap);

            if (_map.TryGetValue(key, out var race))
            {
                bitmap.Dispose();
                race.Refs++;
                Touch(race);
                return new Lease(this, race);
            }

            var entry = new Entry { Key = key, Bitmap = bitmap, Bytes = bytes, Refs = 1 };
            entry.Node = _lru.AddFirst(key);
            _map[key] = entry;
            _totalBytes += bytes;
            EvictIfNeeded();
            return new Lease(this, entry);
        }
    }

    private void Touch(Entry entry)
    {
        if (entry.Node is null) return;
        _lru.Remove(entry.Node);
        _lru.AddFirst(entry.Node);
    }

    private void EvictIfNeeded()
    {
        while ((_map.Count > MaxEntries || _totalBytes > MaxBytes) && _lru.Last is { } tail)
        {
            string victimKey = tail.Value;
            _lru.RemoveLast();
            if (!_map.Remove(victimKey, out var victim)) continue;
            victim.Evicted = true;
            _totalBytes -= victim.Bytes;
            if (victim.Refs <= 0 && !victim.Disposed)
            {
                victim.Disposed = true;
                victim.Bitmap.Dispose();
            }
        }
    }

    private void Release(Entry entry)
    {
        lock (_gate)
        {
            entry.Refs--;
            if (entry.Refs <= 0 && (entry.Evicted || _disposed) && !entry.Disposed)
            {
                entry.Disposed = true;
                entry.Bitmap.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var entry in _map.Values)
            {
                entry.Evicted = true;
                if (entry.Refs <= 0 && !entry.Disposed)
                {
                    entry.Disposed = true;
                    entry.Bitmap.Dispose();
                }
            }
            _map.Clear();
            _inflightLocks.Clear();
            _lru.Clear();
            _totalBytes = 0;
        }
    }
}
