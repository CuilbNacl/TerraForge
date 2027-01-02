using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Merch.Core;

public enum PairedExportConflictAction
{
    UseNumbered,
    Overwrite,
    Cancel
}

public readonly record struct ExistingTargetStamp(long Length, long LastWriteUtcTicks, string ContentSha256);

public sealed record PairedExportPlan(
    string PngPath,
    string PsdPath,
    bool PngExists,
    bool PsdExists,
    string NumberedPngPath,
    string NumberedPsdPath,
    ExistingTargetStamp? PngStamp = null,
    ExistingTargetStamp? PsdStamp = null)
{
    public bool HasConflict => PngExists || PsdExists;
}

public sealed class PairedExportRollbackException : IOException
{
    public IReadOnlyList<string> PreservedBackups { get; }
    public IReadOnlyList<string> UnrecoveredTargets { get; }

    public PairedExportRollbackException(
        string message,
        IReadOnlyList<string> unrecoveredTargets,
        IReadOnlyList<string> preservedBackups,
        Exception innerException)
        : base(message, innerException)
    {
        UnrecoveredTargets = unrecoveredTargets;
        PreservedBackups = preservedBackups;
    }
}

public static class PairedExportWriter
{
    public static void GuardSource(string? destination, params string?[] sources)
    {
        if (string.IsNullOrWhiteSpace(destination)) return;
        var target = Path.GetFullPath(destination);
        var identity = File.Exists(target) ? TryGetFileIdentity(target) : null;
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            if (string.Equals(target, Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase) ||
                identity is { HasKernelFileId: true } && TryGetFileIdentity(source) == identity)
                throw new IOException("输出路径与原始素材相同，请另存为新文件。 / Choose a different file to preserve the original.");
        }
    }

    private readonly record struct FileIdentity(uint VolumeSerial, uint FileIndexHigh, uint FileIndexLow, long CreationUtcTicks, bool HasKernelFileId);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] IhdrTag = [(byte)'I', (byte)'H', (byte)'D', (byte)'R'];
    private static readonly byte[] IdatTag = [(byte)'I', (byte)'D', (byte)'A', (byte)'T'];
    private static readonly byte[] IendTag = [(byte)'I', (byte)'E', (byte)'N', (byte)'D'];
    private static readonly byte[] PsdSignature = [(byte)'8', (byte)'B', (byte)'P', (byte)'S'];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static PairedExportPlan Plan(string directory, string stem)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Export directory is required.", nameof(directory));
        if (string.IsNullOrWhiteSpace(stem))
            throw new ArgumentException("File stem is required.", nameof(stem));

        string pngPath = Path.Combine(directory, $"{stem}-promo.png");
        string psdPath = Path.Combine(directory, $"{stem}.psd");
        ExistingTargetStamp? pngStamp = TryGetStamp(pngPath);
        ExistingTargetStamp? psdStamp = TryGetStamp(psdPath);
        var (numPng, numPsd) = FindNextNumberedPair(directory, stem);
        return new PairedExportPlan(pngPath, psdPath, pngStamp.HasValue, psdStamp.HasValue, numPng, numPsd, pngStamp, psdStamp);
    }

    public static (string PngPath, string PsdPath) FindNextNumberedPair(string directory, string stem, int startIndex = 2)
    {
        for (int n = Math.Max(2, startIndex); n < 100_000; n++)
        {
            string png = Path.Combine(directory, $"{stem}-{n}-promo.png");
            string psd = Path.Combine(directory, $"{stem}-{n}.psd");
            if (!File.Exists(png) && !File.Exists(psd))
                return (png, psd);
        }
        string unique = Guid.NewGuid().ToString("N")[..8];
        return (Path.Combine(directory, $"{stem}-{unique}-promo.png"), Path.Combine(directory, $"{stem}-{unique}.psd"));
    }

    public static (string PngPath, string PsdPath) CommitPair(
        string directory,
        string stem,
        ReadOnlySpan<byte> pngBytes,
        ReadOnlySpan<byte> psdBytes,
        PairedExportConflictAction conflictAction,
        Action<string>? faultHook = null,
        PairedExportPlan? confirmedPlan = null,
        Func<bool>? preCommitGuard = null)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Export directory does not exist: {directory}");
        ValidatePngStructure(pngBytes);
        ValidatePsdStructure(psdBytes);

        var plan = confirmedPlan ?? Plan(directory, stem);
        if (plan.HasConflict && conflictAction == PairedExportConflictAction.Cancel)
            throw new OperationCanceledException("Paired export cancelled due to existing file conflict.");

        string token = Guid.NewGuid().ToString("N")[..12];
        string tmpPng = Path.Combine(directory, $".tf-export-{token}-promo.png.tmp");
        string tmpPsd = Path.Combine(directory, $".tf-export-{token}.psd.tmp");
        string pngHash = Convert.ToHexString(SHA256.HashData(pngBytes));
        string psdHash = Convert.ToHexString(SHA256.HashData(psdBytes));

        try
        {
            // Phase 1: Write and verify both temp files on the same volume before touching any destination.
            WriteAndVerifyTemp(tmpPng, pngBytes);
            WriteAndVerifyTemp(tmpPsd, psdBytes);
            FileIdentity? pngIdentity = TryGetFileIdentity(tmpPng);
            FileIdentity? psdIdentity = TryGetFileIdentity(tmpPsd);
            faultHook?.Invoke("after_temp_write");

            if (preCommitGuard is not null && !preCommitGuard())
                throw new OperationCanceledException("Export aborted because document or template state changed before commit.");

            // Phase 2: Re-check conflicts/confirmations right before committing.
            if (conflictAction == PairedExportConflictAction.Overwrite)
                return CommitOverwritePair(plan, tmpPng, tmpPsd, pngHash, psdHash, pngIdentity, psdIdentity, token, faultHook, preCommitGuard);

            return CommitNonOverwritePair(directory, stem, tmpPng, tmpPsd, pngHash, pngIdentity, faultHook, preCommitGuard);
        }
        finally
        {
            TryDeleteFile(tmpPng);
            TryDeleteFile(tmpPsd);
        }
    }

    public static void WriteSingleAtomic(string path, ReadOnlySpan<byte> bytes, bool isPsd,
        Action<string>? faultHook = null, Func<bool>? preCommitGuard = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Output path is required.", nameof(path));
        if (isPsd) ValidatePsdStructure(bytes);
        else ValidatePngStructure(bytes);

        string fullPath = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("Cannot resolve output directory.");
        if (!Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Export directory does not exist: {dir}");

        string token = Guid.NewGuid().ToString("N")[..12];
        string tmp = Path.Combine(dir, $".tf-export-{token}.tmp");
        string bak = Path.Combine(dir, $"{Path.GetFileName(fullPath)}.recovery-{token}.bak");
        try
        {
            WriteAndVerifyTemp(tmp, bytes);
            faultHook?.Invoke("after_temp_write");

            if (preCommitGuard is not null && !preCommitGuard())
                throw new OperationCanceledException("Export aborted because document or template state changed before commit.");

            faultHook?.Invoke("before_commit");
            // Final commit-boundary guard check immediately prior to File.Replace / File.Move
            if (preCommitGuard is not null && !preCommitGuard())
                throw new OperationCanceledException("Export aborted because document or template state changed at commit boundary.");

            if (File.Exists(fullPath))
            {
                RejectReparsePoint(fullPath);
                // Single on-volume atomic swap (ReplaceFileW on Windows): zero empty-target window!
                File.Replace(tmp, fullPath, bak, ignoreMetadataErrors: true);
                TryDeleteFile(bak);
            }
            else
            {
                // Refuses to overwrite if a third-party file appeared concurrently.
                File.Move(tmp, fullPath, overwrite: false);
            }
        }
        finally
        {
            TryDeleteFile(tmp);
        }
    }

    private static (string PngPath, string PsdPath) CommitNonOverwritePair(
        string directory, string stem, string tmpPng, string tmpPsd, string pngHash, FileIdentity? pngIdentity,
        Action<string>? faultHook, Func<bool>? preCommitGuard)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            var fresh = Plan(directory, stem);
            string targetPng = fresh.HasConflict ? fresh.NumberedPngPath : fresh.PngPath;
            string targetPsd = fresh.HasConflict ? fresh.NumberedPsdPath : fresh.PsdPath;
            if (File.Exists(targetPng) || File.Exists(targetPsd))
                continue;

            if (preCommitGuard is not null && !preCommitGuard())
                throw new OperationCanceledException("Export aborted because document or template state changed before commit.");

            bool pngCommitted = false;
            try
            {
                File.Move(tmpPng, targetPng, overwrite: false);
                pngCommitted = true;
                faultHook?.Invoke("before_second_commit");
                if (preCommitGuard is not null && !preCommitGuard())
                    throw new OperationCanceledException("Export aborted because document or template state changed before second commit.");
                File.Move(tmpPsd, targetPsd, overwrite: false);
                return (targetPng, targetPsd);
            }
            catch (IOException) when (!pngCommitted && attempt < 15 && (File.Exists(targetPng) || File.Exists(targetPsd)))
            {
                continue;
            }
            catch (Exception ex)
            {
                if (pngCommitted && !TryDeleteOwnFileWithRetry(targetPng, pngHash, pngIdentity))
                {
                    throw new PairedExportRollbackException(
                        $"Second file commit failed and newly created '{Path.GetFileName(targetPng)}' could not be safely removed.",
                        [targetPng], [], ex);
                }
                throw;
            }
        }
        throw new IOException("Could not reserve a unique paired export filename after multiple attempts.");
    }

    private static (string PngPath, string PsdPath) CommitOverwritePair(
        PairedExportPlan confirmedPlan, string tmpPng, string tmpPsd, string pngHash, string psdHash,
        FileIdentity? pngIdentity, FileIdentity? psdIdentity,
        string token, Action<string>? faultHook, Func<bool>? preCommitGuard)
    {
        string targetPng = confirmedPlan.PngPath;
        string targetPsd = confirmedPlan.PsdPath;

        // Re-verify EACH target (existence + length + mtime + full SHA-256) against user confirmation!
        VerifyConfirmedTarget(targetPng, confirmedPlan.PngExists, confirmedPlan.PngStamp, "PNG");
        VerifyConfirmedTarget(targetPsd, confirmedPlan.PsdExists, confirmedPlan.PsdStamp, "PSD");

        string dir = Path.GetDirectoryName(Path.GetFullPath(targetPng))!;
        string bakPng = Path.Combine(dir, $"{Path.GetFileName(targetPng)}.recovery-{token}.bak");
        string bakPsd = Path.Combine(dir, $"{Path.GetFileName(targetPsd)}.recovery-{token}.bak");

        bool pngBackedUp = false;
        bool psdBackedUp = false;
        bool pngCommitted = false;
        bool psdCommitted = false;

        try
        {
            if (confirmedPlan.PngExists)
            {
                RejectReparsePoint(targetPng);
                File.Move(targetPng, bakPng, overwrite: false);
                pngBackedUp = true;
                VerifyBackupMatchesConfirmed(bakPng, confirmedPlan.PngStamp, "PNG");
            }
            else if (File.Exists(targetPng))
            {
                throw new IOException($"Unconfirmed file appeared at '{Path.GetFileName(targetPng)}' before commit; refusing overwrite.");
            }

            if (confirmedPlan.PsdExists)
            {
                RejectReparsePoint(targetPsd);
                File.Move(targetPsd, bakPsd, overwrite: false);
                psdBackedUp = true;
                VerifyBackupMatchesConfirmed(bakPsd, confirmedPlan.PsdStamp, "PSD");
            }
            else if (File.Exists(targetPsd))
            {
                throw new IOException($"Unconfirmed file appeared at '{Path.GetFileName(targetPsd)}' before commit; refusing overwrite.");
            }
            faultHook?.Invoke("after_backup");

            if (preCommitGuard is not null && !preCommitGuard())
                throw new OperationCanceledException("Export aborted because document or template state changed before commit.");

            File.Move(tmpPng, targetPng, overwrite: false);
            pngCommitted = true;
            faultHook?.Invoke("before_second_commit");
            if (preCommitGuard is not null && !preCommitGuard())
                throw new OperationCanceledException("Export aborted because document or template state changed before second commit.");
            File.Move(tmpPsd, targetPsd, overwrite: false);
            psdCommitted = true;

            TryDeleteFile(bakPng);
            TryDeleteFile(bakPsd);
            return (targetPng, targetPsd);
        }
        catch (Exception ex)
        {
            var unrecovered = new List<string>();
            var preservedBackups = new List<string>();

            // Rollback ONLY deletes files that THIS transaction actually created & moved (verified by BOTH
            // kernel file identity AND SHA-256). Even a newly-created third-party file with identical bytes
            // has a different file index and will NOT be deleted!
            if (psdCommitted && !TryDeleteOwnFileWithRetry(targetPsd, psdHash, psdIdentity))
                unrecovered.Add(targetPsd);
            if (pngCommitted && !TryDeleteOwnFileWithRetry(targetPng, pngHash, pngIdentity))
                unrecovered.Add(targetPng);

            if (pngBackedUp && File.Exists(bakPng))
            {
                if (!TryRestoreBackupWithoutDeletingForeign(bakPng, targetPng))
                {
                    if (!unrecovered.Contains(targetPng)) unrecovered.Add(targetPng);
                    preservedBackups.Add(bakPng);
                }
            }
            if (psdBackedUp && File.Exists(bakPsd))
            {
                if (!TryRestoreBackupWithoutDeletingForeign(bakPsd, targetPsd))
                {
                    if (!unrecovered.Contains(targetPsd)) unrecovered.Add(targetPsd);
                    preservedBackups.Add(bakPsd);
                }
            }

            if (unrecovered.Count > 0 || preservedBackups.Count > 0)
            {
                throw new PairedExportRollbackException(
                    $"Paired export failed and rollback was incomplete (unrecovered/occupied: {string.Join(", ", unrecovered.Select(Path.GetFileName))}). Original backup(s) preserved at: {string.Join(", ", preservedBackups)}.",
                    unrecovered, preservedBackups, ex);
            }
            throw;
        }
    }

    // Stage every stream before publishing any output. Atomic per file, with compensating
    // rollback across files (including outputs in different directories or volumes).
    public static void WriteBatch(IEnumerable<(string Path, Action<Stream> Write)> outputs)
    {
        var names = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var items = new List<BatchItem>();
        foreach (var (path, write) in outputs)
        {
            // Windows can silently trim the last component during normalization.
            if (string.IsNullOrWhiteSpace(path) || path.TrimEnd() != path || path.EndsWith('.'))
                throw new IOException($"Invalid output file: {path}");
            var target = Path.GetFullPath(path);
            if (!names.Add(target)) throw new ArgumentException($"Duplicate output path: {target}");
            var name = Path.GetFileName(target);
            if (string.IsNullOrWhiteSpace(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Directory.Exists(target))
                throw new IOException($"Invalid output file: {target}");
            var dir = Path.GetDirectoryName(target);
            if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"Export directory does not exist: {dir}");
            if (File.Exists(target)) RejectReparsePoint(target);
            var prefix = Path.Combine(dir, $".tf-export-{Guid.NewGuid():N}");
            items.Add(new(target, write, TryGetStamp(target), prefix + ".tmp", prefix + ".bak"));
        }

        try
        {
            foreach (var item in items) item.Stage();
            foreach (var item in items) item.Commit();
        }
        catch (Exception error)
        {
            var failed = new List<string>();
            var backups = new List<string>();
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var item = items[i];
                if (item.Rollback()) continue;
                failed.Add(item.Target);
                if (File.Exists(item.Backup)) backups.Add(item.Backup);
            }
            if (failed.Count > 0)
                throw new PairedExportRollbackException(
                    $"{error.Message} Could not roll back: {string.Join(", ", failed)}. Preserved backups: {string.Join(", ", backups)}",
                    failed, backups, error);
            throw;
        }
        finally
        {
            foreach (var item in items) item.RemoveTemp();
        }
        foreach (var item in items) if (item.Original != null) TryDeleteFile(item.Backup);
    }

    private sealed record BatchItem(string Target, Action<Stream> Write, ExistingTargetStamp? Original, string Temp, string Backup)
    {
        private bool _created, _published, _replacing;
        private ExistingTargetStamp _staged;
        private FileIdentity? _identity;

        public void Stage()
        {
            long length;
            using (var stream = new FileStream(Temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                _created = true;
                Write(stream);
                stream.Flush(flushToDisk: true);
                length = stream.Length;
            }
            _staged = TryGetStamp(Temp) ?? throw new IOException($"Missing temporary output for {Target}");
            if (length == 0 || length != _staged.Length) throw new IOException($"Incomplete output for {Target}");
            _identity = TryGetFileIdentity(Temp) ?? throw new IOException($"Cannot identify temporary output for {Target}");
        }

        public void Commit()
        {
            if (TryGetFileIdentity(Temp) != _identity || TryGetStamp(Temp) != _staged)
                throw new IOException($"Temporary output changed during export: {Target}");
            if (TryGetStamp(Target) != Original) throw new IOException($"Output changed during export: {Target}");
            if (Original != null)
            {
                RejectReparsePoint(Target);
                _replacing = true;
                File.Replace(Temp, Target, Backup, ignoreMetadataErrors: true);
            }
            else File.Move(Temp, Target, overwrite: false);
            _published = true;
            if (Original != null) VerifyBackupMatchesConfirmed(Backup, Original, Target);
        }

        public bool Rollback()
        {
            // ReplaceFile can move the old file to the backup before reporting a failure.
            if (!_published) return !_replacing || !File.Exists(Backup) || TryRestoreBackupWithoutDeletingForeign(Backup, Target);
            if (Original != null && !File.Exists(Backup)) return false;
            if (!TryDeleteOwnFileWithRetry(Target, _staged.ContentSha256, _identity)) return false;
            return Original == null || TryRestoreBackupWithoutDeletingForeign(Backup, Target);
        }

        public void RemoveTemp()
        {
            if (_created && !_published && (_identity == null || TryGetFileIdentity(Temp) == _identity))
                TryDeleteFile(Temp);
        }
    }

    private static void VerifyConfirmedTarget(string path, bool expectedExists, ExistingTargetStamp? expectedStamp, string label)
    {
        var current = TryGetStamp(path);
        if (!expectedExists && current.HasValue)
            throw new IOException($"An unconfirmed {label} file appeared at '{Path.GetFileName(path)}' after confirmation; overwrite aborted.");
        if (expectedExists && expectedStamp.HasValue && current.HasValue && current.Value != expectedStamp.Value)
            throw new IOException($"The existing {label} file '{Path.GetFileName(path)}' changed on disk after confirmation; overwrite aborted.");
    }

    private static void VerifyBackupMatchesConfirmed(string backupPath, ExistingTargetStamp? expectedStamp, string label)
    {
        if (!expectedStamp.HasValue) return;
        var actual = TryGetStamp(backupPath);
        if (!actual.HasValue || !string.Equals(actual.Value.ContentSha256, expectedStamp.Value.ContentSha256, StringComparison.Ordinal))
            throw new IOException($"The existing {label} file changed immediately before commit; overwrite aborted and original restored.");
    }

    private static ExistingTargetStamp? TryGetStamp(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536);
        long len = fs.Length;
        long ticks = File.GetLastWriteTimeUtc(path).Ticks;
        string sha = Convert.ToHexString(SHA256.HashData(fs));
        return new ExistingTargetStamp(len, ticks, sha);
    }

    private static FileIdentity? TryGetFileIdentity(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (OperatingSystem.IsWindows() && GetFileInformationByHandle(fs.SafeFileHandle, out var info))
            {
                // Do NOT include CreationTime when kernel FileId is available: Windows NTFS File System Tunneling
                // inherits the previous file's CreationTime when moving tmp -> existing name, while VolumeSerial + FileIndex
                // strictly identify the exact underlying NTFS file record!
                return new FileIdentity(info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow, 0, HasKernelFileId: true);
            }
            long creationTicks = File.GetCreationTimeUtc(path).Ticks;
            return new FileIdentity(0, 0, 0, creationTicks, HasKernelFileId: false);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteAndVerifyTemp(string tempPath, ReadOnlySpan<byte> bytes)
    {
        using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536))
        {
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        var info = new FileInfo(tempPath);
        if (!info.Exists || info.Length != bytes.Length)
            throw new IOException($"Temporary export file verification failed: {Path.GetFileName(tempPath)}");
    }

    private static void ValidatePngStructure(ReadOnlySpan<byte> bytes)
    {
        // Minimal valid PNG: 8B signature + 25B IHDR + >=13B IDAT + 12B IEND = 58 bytes
        if (bytes.Length < 58 || !bytes[..8].SequenceEqual(PngSignature))
            throw new InvalidDataException("Encoded PNG payload is truncated or has an invalid signature.");
        uint ihdrLen = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4));
        if (ihdrLen != 13 || !bytes.Slice(12, 4).SequenceEqual(IhdrTag))
            throw new InvalidDataException("Encoded PNG payload is missing a valid IHDR chunk.");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4));
        if (width == 0 || height == 0)
            throw new InvalidDataException("Encoded PNG payload has zero dimensions.");

        int pos = 8;
        bool foundIend = false;
        long totalIdatBytes = 0;
        while (pos + 12 <= bytes.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(pos, 4));
            var tag = bytes.Slice(pos + 4, 4);
            long next = (long)pos + 12L + len;
            if (next > bytes.Length)
                throw new InvalidDataException("Encoded PNG payload contains a truncated chunk.");

            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(pos + 8 + (int)len, 4));
            uint computedCrc = ComputeCrc32(bytes.Slice(pos + 4, 4 + (int)len));
            if (storedCrc != computedCrc)
                throw new InvalidDataException($"Encoded PNG payload failed CRC check on chunk '{System.Text.Encoding.ASCII.GetString(tag)}'.");

            if (tag.SequenceEqual(IdatTag))
                totalIdatBytes += len;

            pos = (int)next;
            if (tag.SequenceEqual(IendTag))
            {
                if (len != 0 || storedCrc != 0xAE426082u)
                    throw new InvalidDataException("Encoded PNG payload has an invalid IEND chunk.");
                foundIend = true;
                break;
            }
        }
        if (!foundIend || pos != bytes.Length)
            throw new InvalidDataException("Encoded PNG payload is missing a clean IEND terminator.");
        if (totalIdatBytes <= 0)
            throw new InvalidDataException("Encoded PNG payload contains no IDAT image data.");
    }

    private static void ValidatePsdStructure(ReadOnlySpan<byte> bytes)
    {
        // Minimal PSD v1: 26-byte header + 3 section lengths + 2B composite compression + image data
        if (bytes.Length < 41 || !bytes[..4].SequenceEqual(PsdSignature))
            throw new InvalidDataException("Encoded PSD payload is truncated or has an invalid signature.");
        ushort version = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4, 2));
        ushort channels = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(12, 2));
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(14, 4));
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(18, 4));
        ushort depth = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(22, 2));
        ushort colorMode = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(24, 2));
        if (version != 1 || channels is < 3 or > 56 || width <= 0 || height <= 0 || depth is not (8 or 16) || colorMode != 3)
            throw new InvalidDataException("Encoded PSD payload has an invalid v1 RGB header.");

        long pos = 26;
        for (int section = 0; section < 3; section++)
        {
            if (pos + 4 > bytes.Length)
                throw new InvalidDataException("Encoded PSD payload is truncated in section headers.");
            uint sectionLen = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice((int)pos, 4));
            long sectionDataStart = pos + 4L;
            if (section == 2 && sectionLen > 0)
            {
                if (sectionLen < 4 || sectionDataStart + 4 > bytes.Length)
                    throw new InvalidDataException("Encoded PSD payload has a truncated layer/mask section.");
                uint layerInfoLen = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice((int)sectionDataStart, 4));
                if (4L + layerInfoLen > sectionLen)
                    throw new InvalidDataException("Encoded PSD payload layer info overflows its section.");
            }
            pos = sectionDataStart + sectionLen;
            if (pos > bytes.Length)
                throw new InvalidDataException("Encoded PSD payload section overflows buffer.");
        }
        if (pos + 2 > bytes.Length)
            throw new InvalidDataException("Encoded PSD payload is missing composite image data.");

        ushort compression = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice((int)pos, 2));
        long compositeDataStart = pos + 2L;
        long remaining = bytes.Length - compositeDataStart;
        long bytesPerRow = (long)width * (depth / 8);
        if (compression == 0)
        {
            long expectedRaw = bytesPerRow * height * channels;
            if (expectedRaw <= 0 || remaining < expectedRaw)
                throw new InvalidDataException("Encoded PSD payload has truncated raw composite image data.");
        }
        else if (compression == 1)
        {
            long totalRows = (long)height * channels;
            long tableBytes = totalRows * 2L;
            if (totalRows <= 0 || remaining < tableBytes)
                throw new InvalidDataException("Encoded PSD payload has truncated RLE composite row table.");
            long cursor = compositeDataStart + tableBytes;
            for (long r = 0; r < totalRows; r++)
            {
                ushort rowLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice((int)(compositeDataStart + r * 2L), 2));
                if (rowLen == 0 || cursor + rowLen > bytes.Length)
                    throw new InvalidDataException("Encoded PSD payload has truncated RLE composite row.");
                ValidatePackBitsRow(bytes.Slice((int)cursor, rowLen), bytesPerRow);
                cursor += rowLen;
            }
        }
        else
        {
            throw new InvalidDataException($"Encoded PSD payload has unsupported composite compression flag: {compression}.");
        }
    }

    private static void ValidatePackBitsRow(ReadOnlySpan<byte> encoded, long expectedDecodedBytes)
    {
        long decoded = 0;
        int i = 0;
        while (i < encoded.Length)
        {
            sbyte header = unchecked((sbyte)encoded[i++]);
            if (header >= 0)
            {
                int literalCount = header + 1;
                if (i + literalCount > encoded.Length)
                    throw new InvalidDataException("Encoded PSD RLE row has truncated literal run.");
                i += literalCount;
                decoded += literalCount;
            }
            else if (header != -128)
            {
                int repeatCount = 1 - header;
                if (i >= encoded.Length)
                    throw new InvalidDataException("Encoded PSD RLE row has truncated repeat run.");
                i++;
                decoded += repeatCount;
            }
            // header == -128 is PackBits no-op (produces 0 decoded bytes)
            if (decoded > expectedDecodedBytes)
                throw new InvalidDataException("Encoded PSD RLE row exceeds expected scanline width.");
        }
        if (decoded != expectedDecodedBytes)
            throw new InvalidDataException($"Encoded PSD RLE row decoded {decoded} bytes instead of expected {expectedDecodedBytes}.");
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static void RejectReparsePoint(string path)
    {
        var attrs = File.GetAttributes(path);
        if (attrs.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Refusing to overwrite symbolic link or reparse point: {Path.GetFileName(path)}");
    }

    private static bool TryDeleteOwnFileWithRetry(string path, string expectedSha256, FileIdentity? expectedIdentity)
    {
        for (int i = 0; i < 3; i++)
        {
            try
            {
                if (!File.Exists(path)) return true;
                if (expectedIdentity.HasValue)
                {
                    var currentId = TryGetFileIdentity(path);
                    if (!currentId.HasValue || currentId.Value != expectedIdentity.Value)
                        return false; // Different file object (e.g. third-party file even with identical bytes) -> DO NOT DELETE!
                }
                var stamp = TryGetStamp(path);
                if (!stamp.HasValue || !string.Equals(stamp.Value.ContentSha256, expectedSha256, StringComparison.Ordinal))
                    return false;
                File.Delete(path);
                return !File.Exists(path);
            }
            catch
            {
                if (i < 2) Thread.Sleep(15);
            }
        }
        return !File.Exists(path);
    }

    private static bool TryRestoreBackupWithoutDeletingForeign(string backupPath, string targetPath)
    {
        for (int i = 0; i < 3; i++)
        {
            try
            {
                if (File.Exists(targetPath))
                    return false; // Target is occupied by another file; preserve BOTH foreign file and backup!
                File.Move(backupPath, targetPath, overwrite: false);
                return true;
            }
            catch
            {
                if (i < 2) Thread.Sleep(15);
            }
        }
        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }
}
