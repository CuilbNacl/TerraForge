using System.Security;
using System.Security.Cryptography;

namespace Merch.Core;

public enum PortraitSourceFailureReason
{
    Missing,
    Unreadable,
    Corrupted,
    Modified
}

public sealed class PortraitSourceException : IOException
{
    public string FilePath { get; }
    public PortraitSourceFailureReason Reason { get; }

    public PortraitSourceException(string filePath, PortraitSourceFailureReason reason, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FilePath = filePath;
        Reason = reason;
    }
}

public readonly record struct PortraitFileStamp(long Length, long LastWriteUtcTicks, string ContentToken)
{
    public string CacheToken => $"{Length:X}_{LastWriteUtcTicks:X}_{ContentToken}";
}

public static class PortraitSourceValidator
{
    private const int SampleBytes = 4096;
    private const long FullHashThresholdBytes = 16L * 1024 * 1024;

    /// <summary>
    /// Opens the portrait source file once, validates existence/readability/non-empty length,
    /// and computes a content stamp on that SAME open handle.
    /// When <paramref name="requireFullContentHash"/> is true (all full-res exports) or the file is
    /// &lt;= 16 MiB, a full-file SHA-256 is computed so any single-byte edit anywhere in the file
    /// (even with restored mtime) invalidates cached pixels.
    /// </summary>
    public static (FileStream Stream, PortraitFileStamp Stamp) OpenAndStampReadableFile(string filePath, bool requireFullContentHash = false)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new PortraitSourceException(filePath ?? "", PortraitSourceFailureReason.Missing, "Portrait file path is empty.");

        if (Directory.Exists(filePath) || !File.Exists(filePath))
            throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Missing,
                $"Portrait source file not found: {Path.GetFileName(filePath)}");

        FileStream? fs = null;
        try
        {
            // FileShare.Read prevents another process/handle from mutating bytes in-place while
            // we hash and decode from this same handle (eliminates validation-to-decode TOCTOU).
            fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
            long length = fs.Length;
            if (length <= 0)
                throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Corrupted,
                    $"Portrait source file is empty: {Path.GetFileName(filePath)}");

            long ticks = File.GetLastWriteTimeUtc(filePath).Ticks;
            string token = (requireFullContentHash || length <= FullHashThresholdBytes)
                ? "S:" + Convert.ToHexString(SHA256.HashData(fs))
                : "W:" + ComputeMultiWindowHash(fs, length).ToString("X16");
            fs.Position = 0;
            var result = (fs, new PortraitFileStamp(length, ticks, token));
            fs = null;
            return result;
        }
        catch (PortraitSourceException)
        {
            fs?.Dispose();
            throw;
        }
        catch (FileNotFoundException ex)
        {
            fs?.Dispose();
            throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Missing,
                $"Portrait source file not found: {Path.GetFileName(filePath)}", ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            fs?.Dispose();
            throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Missing,
                $"Portrait source directory not found: {Path.GetFileName(filePath)}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            fs?.Dispose();
            throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Unreadable,
                $"Portrait source file cannot be read (permission denied): {Path.GetFileName(filePath)}", ex);
        }
        catch (SecurityException ex)
        {
            fs?.Dispose();
            throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Unreadable,
                $"Portrait source file cannot be read (security error): {Path.GetFileName(filePath)}", ex);
        }
        catch (IOException ex)
        {
            fs?.Dispose();
            throw new PortraitSourceException(filePath, PortraitSourceFailureReason.Unreadable,
                $"Portrait source file cannot be read: {ex.Message}", ex);
        }
    }

    public static PortraitFileStamp ProbeReadableFile(string filePath, bool requireFullContentHash = false)
    {
        var (fs, stamp) = OpenAndStampReadableFile(filePath, requireFullContentHash);
        using (fs)
            return stamp;
    }

    public static PortraitFileStamp? ValidateSnapshotSource(DocumentSnapshot doc, bool requireFullContentHash = false)
    {
        if (!doc.PortraitAsset.IsEmpty)
            return null;
        if (string.IsNullOrWhiteSpace(doc.PortraitFilePath))
            return null;
        var stamp = ProbeReadableFile(doc.PortraitFilePath, requireFullContentHash || doc.ExpectedPortraitToken != null);
        CheckContent(doc.PortraitFilePath, doc.ExpectedPortraitToken, stamp);
        return stamp;
    }

    public static void CheckContent(string path, string? expected, PortraitFileStamp current)
    {
        if (expected != null && expected != current.ContentToken)
            throw new PortraitSourceException(path, PortraitSourceFailureReason.Modified,
                "原图内容已改变，请重新定位原图或明确导入新立绘。 / Source changed. Relocate the original or import a new portrait.");
    }

    public static FileStream OpenVerified(string path, string? expected)
    {
        var (stream, stamp) = OpenAndStampReadableFile(path, true);
        try { CheckContent(path, expected, stamp); return stream; }
        catch { stream.Dispose(); throw; }
    }

    private static ulong ComputeMultiWindowHash(FileStream fs, long length)
    {
        const ulong fnvOffset = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;
        ulong hash = fnvOffset;

        Span<byte> buf = stackalloc byte[SampleBytes];
        // Sample head, 16 evenly spaced interior windows (including exact midpoint), and tail.
        const int interiorSamples = 16;
        fs.Position = 0;
        hash = Mix(hash, buf[..ReadUpTo(fs, buf)], fnvPrime);

        long usable = Math.Max(0, length - SampleBytes);
        for (int i = 1; i <= interiorSamples; i++)
        {
            long pos = usable * i / (interiorSamples + 1);
            fs.Position = pos;
            hash = Mix(hash, buf[..ReadUpTo(fs, buf)], fnvPrime);
        }
        // Explicit exact midpoint sample
        fs.Position = Math.Max(0, (length / 2) - (SampleBytes / 2));
        hash = Mix(hash, buf[..ReadUpTo(fs, buf)], fnvPrime);

        // Tail sample
        fs.Position = Math.Max(0, length - SampleBytes);
        hash = Mix(hash, buf[..ReadUpTo(fs, buf)], fnvPrime);
        return hash;
    }

    private static int ReadUpTo(Stream stream, Span<byte> destination)
    {
        int total = 0;
        while (total < destination.Length)
        {
            int n = stream.Read(destination[total..]);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static ulong Mix(ulong hash, ReadOnlySpan<byte> data, ulong prime)
    {
        foreach (byte b in data)
        {
            hash ^= b;
            hash *= prime;
        }
        return hash;
    }
}
