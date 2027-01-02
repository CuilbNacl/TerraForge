using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Merch.Core;
using SkiaSharp;

[assembly: InternalsVisibleTo("Merch.Tests")]

namespace Merch.Rendering;

/// <summary>
/// Thread-safe bounded LRU cache. Portrait decodes use unpremultiplied RGBA8888,
/// while package artwork keeps Skia's native pixel format.
/// Supports streaming row-by-row downsampling via SKCodec so 20000×20000 PNG/JPG files
/// decode directly into a crisp proxy (~16–36 MiB) without ever allocating 1.53 GiB!
/// </summary>
public sealed class BitmapDecodeCache : IDisposable
{
    private readonly int _maxEntries;
    private readonly long _maxBytes;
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

        internal Lease(BitmapDecodeCache owner, Entry entry, string? sourceStampToken = null)
        {
            _owner = owner;
            _entry = entry;
            _standalone = null;
            SourceStampToken = sourceStampToken;
        }

        internal Lease(SKBitmap standalone, string? sourceStampToken = null)
        {
            _owner = null;
            _entry = null;
            _standalone = standalone;
            SourceStampToken = sourceStampToken;
        }

        /// <summary>
        /// Exact <see cref="PortraitFileStamp.CacheToken"/> computed on the same <see cref="FileShare.Read"/>
        /// handle that produced <see cref="Bitmap"/> (null for in-memory assets).
        /// </summary>
        public string? SourceStampToken { get; }

        internal Lease WithSourceStamp(string? sourceStampToken)
        {
            if (SourceStampToken == sourceStampToken) return this;
            if (_entry is not null)
            {
                // Transfer ownership of the existing ref-count to the wrapped lease without double-releasing
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    throw new ObjectDisposedException(nameof(Lease));
                return new Lease(_owner!, _entry, sourceStampToken);
            }
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                throw new ObjectDisposedException(nameof(Lease));
            return new Lease(_standalone!, sourceStampToken);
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
    private readonly SemaphoreSlim _decodeConcurrency = new(2, 2);
    private readonly Dictionary<string, Entry> _map = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InflightLock> _inflightLocks = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private long _totalBytes;
    private bool _disposed;

    public BitmapDecodeCache() : this(8, 320L * 1024 * 1024) { }

    internal BitmapDecodeCache(int maxEntries, long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _maxEntries = maxEntries;
        _maxBytes = maxBytes;
    }

    public Lease Decode(ImmutableMediaBytes asset, string errorMessage = "The image could not be decoded.",
        string? cacheKey = null, int maxEdge = 0)
    {
        int effectiveCap = Math.Max(0, maxEdge);
        string baseKey = !string.IsNullOrEmpty(cacheKey) ? cacheKey : $"mb:{asset.AssetId}";
        return GetOrDecode($"{baseKey}:e{effectiveCap}", (asset, effectiveCap, errorMessage), static args =>
        {
            using var stream = args.asset.OpenReadStream();
            return DecodeStreamBounded(stream, args.effectiveCap, args.errorMessage);
        });
    }

    public Lease Decode(ReadOnlyMemory<byte> encoded, string errorMessage = "The image could not be decoded.",
        string? cacheKey = null, int maxEdge = 0)
    {
        int effectiveCap = Math.Max(0, maxEdge);
        string baseKey = !string.IsNullOrEmpty(cacheKey)
            ? cacheKey
            : $"{encoded.Length}:{Convert.ToHexString(SHA256.HashData(encoded.Span))}";
        return GetOrDecode($"{baseKey}:e{effectiveCap}", (encoded, effectiveCap, errorMessage), static args =>
        {
            using var stream = new MemoryStream(args.encoded.ToArray(), writable: false);
            return DecodeStreamBounded(stream, args.effectiveCap, args.errorMessage);
        });
    }

    // Only successful decodes enter the LRU. The first reference is acquired
    // under the cache lock, so even immediate eviction cannot invalidate a lease.
    internal Lease GetOrDecode<T>(string key, T source, Func<T, SKBitmap> decode)
    {
        if (TryGetCached(key, out var cached)) return cached;
        var keyLock = AcquireInflightLock(key);
        try
        {
            lock (keyLock.Gate)
            {
                if (TryGetCached(key, out cached)) return cached;
                _decodeConcurrency.Wait();
                try
                {
                    return StoreAndLease(key, decode(source));
                }
                finally { _decodeConcurrency.Release(); }
            }
        }
        finally { ReleaseInflightLock(key, keyLock); }
    }

    public Lease DecodeFile(string path, string cacheKey, int maxEdge = 0, string errorMessage = "The image could not be decoded.")
    {
        int effectiveCap = maxEdge > 0 ? maxEdge : 0;
        bool requireFullHash = effectiveCap == 0;
        var (fs, stamp) = PortraitSourceValidator.OpenAndStampReadableFile(path, requireFullContentHash: requireFullHash);
        using (fs)
        {
            string key = $"{cacheKey}:{stamp.CacheToken}:e{effectiveCap}";

            if (TryGetCached(key, out var cached))
                return cached.WithSourceStamp(stamp.CacheToken);

            var keyLock = AcquireInflightLock(key);
            try
            {
                lock (keyLock.Gate)
                {
                    if (TryGetCached(key, out cached))
                        return cached.WithSourceStamp(stamp.CacheToken);

                    _decodeConcurrency.Wait();
                    try
                    {
                        fs.Position = 0;
                        var bitmap = DecodeStreamBounded(fs, effectiveCap, errorMessage);
                        return StoreAndLease(key, bitmap).WithSourceStamp(stamp.CacheToken);
                    }
                    catch (PortraitSourceException)
                    {
                        throw;
                    }
                    catch (InvalidDataException ex)
                    {
                        throw new PortraitSourceException(path, PortraitSourceFailureReason.Corrupted,
                            $"Portrait source file is corrupted or unsupported: {Path.GetFileName(path)}", ex);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        throw new PortraitSourceException(path, PortraitSourceFailureReason.Unreadable,
                            $"Portrait source file cannot be read: {Path.GetFileName(path)}", ex);
                    }
                    catch (IOException ex)
                    {
                        throw new PortraitSourceException(path, PortraitSourceFailureReason.Unreadable,
                            $"Portrait source file cannot be read: {ex.Message}", ex);
                    }
                    finally
                    {
                        _decodeConcurrency.Release();
                    }
                }
            }
            finally
            {
                ReleaseInflightLock(key, keyLock);
            }
        }
    }

    /// <summary>
    /// Decodes a portrait straight into an RGBA8888 unpremultiplied buffer capped at maxEdge,
    /// optionally applying Alpha Levels LUT (for instant GPU drag proxy in the UI).
    /// </summary>
    public Lease DecodeWithLevels(ImmutableMediaBytes asset, string? filePath, string? baseCacheKey, int maxEdge,
        bool applyLevels, int alphaBlack, int alphaWhite, float alphaGamma, string errorMessage = "The image could not be decoded.")
    {
        bool useFile = asset.IsEmpty && !string.IsNullOrWhiteSpace(filePath);
        if (!applyLevels)
        {
            return useFile
                ? DecodeFile(filePath!, baseCacheKey ?? $"pf:{filePath}", maxEdge, errorMessage)
                : Decode(asset, errorMessage, baseCacheKey, maxEdge);
        }

        int cap = maxEdge > 0 ? maxEdge : 0;
        int b = Math.Clamp(alphaBlack, 0, 254);
        int w = Math.Clamp(alphaWhite, b + 1, 255);
        float safeGamma = float.IsFinite(alphaGamma) ? Math.Clamp(alphaGamma, 0.05f, 5f) : 1f;
        int gMilli = (int)Math.Round(safeGamma * 1000f);
        float qGamma = gMilli / 1000f;

        if (useFile)
        {
            var (fs, stamp) = PortraitSourceValidator.OpenAndStampReadableFile(filePath!, requireFullContentHash: cap == 0);
            using (fs)
            {
                string rawBase = string.IsNullOrEmpty(baseCacheKey) ? $"pf:{filePath}" : baseCacheKey;
                string rawKey = $"{rawBase}:{stamp.CacheToken}:e{cap}";
                string lvKey = $"{rawBase}:{stamp.CacheToken}:e{cap}:lv{b}_{w}_{gMilli}";

                if (TryGetCached(lvKey, out var cached))
                    return cached.WithSourceStamp(stamp.CacheToken);

                var keyLock = AcquireInflightLock(lvKey);
                try
                {
                    lock (keyLock.Gate)
                    {
                        if (TryGetCached(lvKey, out cached))
                            return cached.WithSourceStamp(stamp.CacheToken);

                        using var rawLease = TryGetCached(rawKey, out var rawHit)
                            ? rawHit
                            : DecodeOpenFileHandleAndCache(filePath!, fs, rawKey, cap, errorMessage);
                        var copy = rawLease.Bitmap.Copy();
                        ApplyAlphaLevelsLut(copy, b, w, qGamma);
                        return StoreAndLease(lvKey, copy).WithSourceStamp(stamp.CacheToken);
                    }
                }
                finally
                {
                    ReleaseInflightLock(lvKey, keyLock);
                }
            }
        }

        string effectiveBase = !string.IsNullOrEmpty(baseCacheKey)
            ? baseCacheKey
            : $"mb:{asset.AssetId}";
        string memLvKey = $"{effectiveBase}:e{cap}:lv{b}_{w}_{gMilli}";

        if (TryGetCached(memLvKey, out var memCached))
            return memCached;

        var memLock = AcquireInflightLock(memLvKey);
        try
        {
            lock (memLock.Gate)
            {
                if (TryGetCached(memLvKey, out memCached))
                    return memCached;

                using var rawLease = Decode(asset, errorMessage, effectiveBase, cap);
                var copy = rawLease.Bitmap.Copy();
                ApplyAlphaLevelsLut(copy, b, w, qGamma);
                return StoreAndLease(memLvKey, copy);
            }
        }
        finally
        {
            ReleaseInflightLock(memLvKey, memLock);
        }
    }

    private Lease DecodeOpenFileHandleAndCache(string path, FileStream fs, string key, int effectiveCap, string errorMessage)
    {
        var rawLock = AcquireInflightLock(key);
        try
        {
            lock (rawLock.Gate)
            {
                if (TryGetCached(key, out var hit))
                    return hit;

                _decodeConcurrency.Wait();
                try
                {
                    fs.Position = 0;
                    var bitmap = DecodeStreamBounded(fs, effectiveCap, errorMessage);
                    return StoreAndLease(key, bitmap);
                }
                catch (PortraitSourceException)
                {
                    throw;
                }
                catch (InvalidDataException ex)
                {
                    throw new PortraitSourceException(path, PortraitSourceFailureReason.Corrupted,
                        $"Portrait source file is corrupted or unsupported: {Path.GetFileName(path)}", ex);
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new PortraitSourceException(path, PortraitSourceFailureReason.Unreadable,
                        $"Portrait source file cannot be read: {Path.GetFileName(path)}", ex);
                }
                catch (IOException ex)
                {
                    throw new PortraitSourceException(path, PortraitSourceFailureReason.Unreadable,
                        $"Portrait source file cannot be read: {ex.Message}", ex);
                }
                finally
                {
                    _decodeConcurrency.Release();
                }
            }
        }
        finally
        {
            ReleaseInflightLock(key, rawLock);
        }
    }

    public Lease DecodeWithLevels(ReadOnlyMemory<byte> encoded, string? filePath, string? baseCacheKey, int maxEdge,
        bool applyLevels, int alphaBlack, int alphaWhite, float alphaGamma, string errorMessage = "The image could not be decoded.")
    {
        if (encoded.IsEmpty)
            return DecodeWithLevels(ImmutableMediaBytes.Empty, filePath, baseCacheKey, maxEdge, applyLevels, alphaBlack, alphaWhite, alphaGamma, errorMessage);
        return DecodeWithLevels(ImmutableMediaBytes.FromCopy(encoded.Span), filePath, baseCacheKey, maxEdge, applyLevels, alphaBlack, alphaWhite, alphaGamma, errorMessage);
    }

    public static RgbaBuffer BuildProxyRgba(string? filePath, ImmutableMediaBytes asset, int maxEdge,
        bool applyLevels = false, int alphaBlack = 175, int alphaWhite = 241, float alphaGamma = 1f)
    {
        bool useFile = asset.IsEmpty && !string.IsNullOrWhiteSpace(filePath);
        try
        {
            using Stream stream = useFile
                ? PortraitSourceValidator.OpenAndStampReadableFile(filePath!, requireFullContentHash: maxEdge <= 0).Stream
                : asset.OpenReadStream();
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
        catch (PortraitSourceException)
        {
            throw;
        }
        catch (InvalidDataException ex) when (useFile)
        {
            throw new PortraitSourceException(filePath!, PortraitSourceFailureReason.Corrupted,
                $"Portrait source file is corrupted or unsupported: {Path.GetFileName(filePath!)}", ex);
        }
    }

    public static RgbaBuffer BuildProxyRgba(string? filePath, ReadOnlyMemory<byte> bytes, int maxEdge,
        bool applyLevels = false, int alphaBlack = 175, int alphaWhite = 241, float alphaGamma = 1f)
    {
        return BuildProxyRgba(filePath, bytes.IsEmpty ? ImmutableMediaBytes.Empty : ImmutableMediaBytes.FromCopy(bytes.Span),
            maxEdge, applyLevels, alphaBlack, alphaWhite, alphaGamma);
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

    internal static string PortraitKey(DocumentSnapshot doc) => doc.PortraitAsset.IsEmpty
        ? $"pf:{doc.PortraitRevision}:{doc.PortraitFilePath}:{doc.ExpectedPortraitToken}"
        : $"mb:{doc.PortraitAsset.AssetId}";

    internal (SKBitmap Bitmap, int NaturalWidth, int NaturalHeight) CopyForEditing(DocumentSnapshot doc, int maxEdge)
    {
        const string error = "The portrait could not be decoded.";
        if (maxEdge < 1) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        // Keep a verified read lock through the cache lookup, including on hits. Without
        // an expected content token a sampled file stamp alone is insufficient for editing.
        if (doc.PortraitAsset.IsEmpty && doc.ExpectedPortraitToken is null)
        {
            var raw = DecodeFileBoundedWithDimensions(doc.PortraitFilePath!, maxEdge, true, error);
            return (raw.Bitmap, raw.NaturalWidth, raw.NaturalHeight);
        }
        using Stream source = doc.PortraitAsset.IsEmpty
            ? PortraitSourceValidator.OpenVerified(doc.PortraitFilePath!, doc.ExpectedPortraitToken)
            : doc.PortraitAsset.OpenReadStream();
        using var probe = SKCodec.Create(new NonClosingStream(source)) ?? throw new InvalidDataException(error);
        var info = probe.Info;
        if (info.Width <= 0 || info.Height <= 0) throw new InvalidDataException(error);
        string key = PortraitKey(doc);
        using var lease = doc.PortraitAsset.IsEmpty
            ? DecodeFile(doc.PortraitFilePath!, key, maxEdge, error)
            : Decode(doc.PortraitAsset, error, key, maxEdge);
        // Alpha adjustments, mip construction and disposal belong exclusively to the editor.
        // SKBitmap.Copy can round semi-transparent RGB through premultiplication.
        var rawBitmap = lease.Bitmap;
        var copy = new SKBitmap(rawBitmap.Info, rawBitmap.RowBytes);
        try
        {
            var target = copy.GetPixelSpan();
            rawBitmap.GetPixelSpan().CopyTo(MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(target), target.Length));
            copy.NotifyPixelsChanged();
            return (copy, info.Width, info.Height);
        }
        catch { copy.Dispose(); throw; }
    }

    public static (SKBitmap Bitmap, int NaturalWidth, int NaturalHeight) DecodeStreamBoundedWithDimensions(
        Stream stream, int maxEdge, string errorMessage = "The image could not be decoded.")
    {
        if (!stream.CanSeek)
            throw new InvalidOperationException("Stream must be seekable to probe image dimensions and decode.");

        long startPos = stream.Position;
        int natW, natH;
        // SKCodec.Create(Stream) takes ownership of its internal SKManagedStream and disposes the
        // wrapped Stream when the codec is disposed. Wrap in NonClosingStream so probing natural
        // dimensions never closes the caller's underlying FileStream before bounded decoding runs.
        using (var probeStream = new NonClosingStream(stream))
        using (var codec = SKCodec.Create(probeStream) ?? throw new InvalidDataException(errorMessage))
        {
            natW = codec.Info.Width;
            natH = codec.Info.Height;
            if (natW <= 0 || natH <= 0)
                throw new InvalidDataException(errorMessage);
        }

        stream.Position = startPos;
        using var decodeStream = new NonClosingStream(stream);
        var bitmap = DecodeStreamBounded(decodeStream, maxEdge, errorMessage);
        return (bitmap, natW, natH);
    }

    public static (SKBitmap Bitmap, int NaturalWidth, int NaturalHeight, PortraitFileStamp Stamp) DecodeFileBoundedWithDimensions(
        string filePath, int maxEdge, bool requireFullContentHash = false, string errorMessage = "The image could not be decoded.")
    {
        var (fs, stamp) = PortraitSourceValidator.OpenAndStampReadableFile(filePath, requireFullContentHash);
        using (fs)
        {
            try
            {
                var (bitmap, natW, natH) = DecodeStreamBoundedWithDimensions(fs, maxEdge, errorMessage);
                return (bitmap, natW, natH, stamp);
            }
            catch (PortraitSourceException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Corrupted,
                    $"Portrait source file is corrupted or unsupported: {Path.GetFileName(filePath)}", ex);
            }
        }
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
            if (_disposed || bytes > _maxBytes)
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
        while ((_map.Count > _maxEntries || _totalBytes > _maxBytes) && _lru.Last is { } tail)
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
        _decodeConcurrency.Dispose();
    }

    /// <summary>
    /// Thin pass-through stream wrapper that intentionally ignores Dispose/Close so SkiaSharp's
    /// SKCodec.Create(Stream) (which disposes its SKManagedStream) cannot close a caller-owned
    /// FileStream while the same open handle is reused for bounded decoding.
    /// </summary>
    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override int ReadByte() => inner.ReadByte();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            // Intentionally keep inner stream open for the caller.
        }
    }
}
