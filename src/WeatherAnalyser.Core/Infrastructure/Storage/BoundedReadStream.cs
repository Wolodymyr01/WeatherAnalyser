namespace WeatherAnalyser.Core;

/// <summary>
/// Wraps a read-only stream and throws <see cref="InvalidDataException"/> if more than <c>maxBytes</c>
/// are read, protecting against decompression bombs and oversized untrusted imports.
/// </summary>
public sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
{
    private long totalRead;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => totalRead;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0) return 0;
        var remaining = maxBytes - totalRead;
        if (remaining <= 0)
        {
            Span<byte> probe = stackalloc byte[1];
            if (inner.Read(probe) > 0)
                throw new InvalidDataException($"File exceeds maximum allowed size of {maxBytes:N0} bytes.");
            return 0;
        }

        var toRead = (int)Math.Min(buffer.Length, remaining + 1);
        var read = inner.Read(buffer[..toRead]);
        totalRead += read;
        if (totalRead > maxBytes)
            throw new InvalidDataException($"File exceeds maximum allowed size of {maxBytes:N0} bytes.");
        return read;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
