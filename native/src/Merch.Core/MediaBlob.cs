using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Merch.Rendering")]
[assembly: InternalsVisibleTo("Merch.Desktop.Avalonia")]
[assembly: InternalsVisibleTo("Merch.Tests")]

namespace Merch.Core;

/// <summary>
/// Truly immutable, thread-safe binary asset with a monotonic O(1) identity for decode caching.
/// The underlying byte array is never exposed via any public Span, Memory, MemoryManager, or
/// MemoryStream.CopyTo path, so external callers cannot mutate snapshot contents in-place even
/// via MemoryMarshal or custom Stream subclasses.
/// </summary>
public sealed class ImmutableMediaBytes
{
    private static long _nextId;
    private readonly byte[] _data;

    public static ImmutableMediaBytes Empty { get; } = new([], 0);

    public long AssetId { get; }
    public int Length => _data.Length;
    public bool IsEmpty => _data.Length == 0;
    public byte this[int index] => _data[index];

    internal ReadOnlySpan<byte> InternalSpan => _data;

    private ImmutableMediaBytes(byte[] ownedData, long assetId)
    {
        _data = ownedData;
        AssetId = assetId;
    }

    public static ImmutableMediaBytes FromCopy(ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
            return Empty;
        return new ImmutableMediaBytes(source.ToArray(), Interlocked.Increment(ref _nextId));
    }

    public static ImmutableMediaBytes FromFile(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        return raw.Length == 0 ? Empty : new ImmutableMediaBytes(raw, Interlocked.Increment(ref _nextId));
    }

    public static ImmutableMediaBytes FromStream(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        byte[] raw = ms.ToArray();
        return raw.Length == 0 ? Empty : new ImmutableMediaBytes(raw, Interlocked.Increment(ref _nextId));
    }

    public void CopyTo(Span<byte> destination) => _data.CopyTo(destination);

    /// <summary>
    /// Creates a read-only <see cref="Stream"/> over the immutable buffer.
    /// Reads copy into caller-supplied buffers and CopyTo/CopyToAsync always transfer via a fresh
    /// temporary buffer so no destination stream can ever obtain a reference to the backing array.
    /// </summary>
    public Stream OpenReadStream() => new ReadOnlyBytesStream(_data);

    public byte[] ToArray() => _data.Length == 0 ? [] : (byte[])_data.Clone();

    public ReadOnlyMemory<byte> ToMemoryCopy() => _data.Length == 0 ? ReadOnlyMemory<byte>.Empty : ToArray();

    private sealed class ReadOnlyBytesStream(byte[] data) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => data.Length;

        public override long Position
        {
            get => _pos;
            set
            {
                if (value < 0 || value > data.Length)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _pos = (int)value;
            }
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            int avail = Math.Min(count, data.Length - _pos);
            if (avail <= 0) return 0;
            Buffer.BlockCopy(data, _pos, buffer, offset, avail);
            _pos += avail;
            return avail;
        }

        public override int Read(Span<byte> buffer)
        {
            int avail = Math.Min(buffer.Length, data.Length - _pos);
            if (avail <= 0) return 0;
            data.AsSpan(_pos, avail).CopyTo(buffer);
            _pos += avail;
            return avail;
        }

        public override int ReadByte() => _pos < data.Length ? data[_pos++] : -1;

        public override void CopyTo(Stream destination, int bufferSize)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
            int remaining = data.Length - _pos;
            if (remaining <= 0) return;
            var scratch = new byte[Math.Min(bufferSize, remaining)];
            while (_pos < data.Length)
            {
                int chunk = Math.Min(scratch.Length, data.Length - _pos);
                Buffer.BlockCopy(data, _pos, scratch, 0, chunk);
                _pos += chunk;
                destination.Write(scratch, 0, chunk);
            }
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
            int remaining = data.Length - _pos;
            if (remaining <= 0) return;
            var scratch = new byte[Math.Min(bufferSize, remaining)];
            while (_pos < data.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int chunk = Math.Min(scratch.Length, data.Length - _pos);
                Buffer.BlockCopy(data, _pos, scratch, 0, chunk);
                _pos += chunk;
                await destination.WriteAsync(scratch.AsMemory(0, chunk), cancellationToken).ConfigureAwait(false);
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _pos + offset,
                SeekOrigin.End => data.Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0 || target > data.Length)
                throw new IOException("Attempted to seek outside stream bounds.");
            _pos = (int)target;
            return _pos;
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
