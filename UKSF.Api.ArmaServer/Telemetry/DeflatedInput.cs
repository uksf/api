namespace UKSF.Api.ArmaServer.Telemetry;

internal sealed class DeflatedInput(Stream inner, long limit) : Stream
{
    private bool _readPastLimit;

    public bool EndedExactlyAtLimit => inner.Position == limit && !_readPastLimit;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(Span<byte> buffer)
    {
        var remaining = limit - inner.Position;
        if (remaining <= 0)
        {
            _readPastLimit = true;
            return 0;
        }

        var count = remaining > 1 ? (int)Math.Min(buffer.Length, remaining - 1) : 1;
        return inner.Read(buffer[..count]);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
