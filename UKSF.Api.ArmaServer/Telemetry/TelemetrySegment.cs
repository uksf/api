using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry;

internal readonly record struct SegmentIdentity(string Run, int Producer, int SegNo);

internal static class TelemetrySegment
{
    internal const int HeaderLimit = 4096;
    internal const long DecodedLimit = 64L * 1024 * 1024;

    private const int TrailerLength = 8;
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(CrcEntry).ToArray();

    public static SegmentIdentity? Validate(string path, CancellationToken cancellationToken, byte[] prefix = null)
    {
        using var file = File.OpenRead(path);
        return Validate(file, cancellationToken, prefix);
    }

    public static SegmentIdentity? Validate(byte[] member, CancellationToken cancellationToken)
    {
        using var file = new MemoryStream(member, false);
        return Validate(file, cancellationToken, null);
    }

    private static SegmentIdentity? Validate(Stream file, CancellationToken cancellationToken, byte[] prefix)
    {
        try
        {
            if (!SkipMemberHeader(file) || file.Length - file.Position < TrailerLength) return null;
            var head = new MemoryStream();
            var crc = 0xFFFFFFFFu;
            long decoded = 0;
            var deflated = new DeflatedInput(file, file.Length - TrailerLength);
            using (var inflate = new DeflateStream(deflated, CompressionMode.Decompress, true))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = inflate.Read(buffer)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var chunk = buffer.AsSpan(0, count);
                    if (prefix is not null && decoded < prefix.Length && !PrefixAgrees(chunk, prefix, decoded)) return null;
                    decoded += count;
                    if (decoded > DecodedLimit) return null;
                    crc = Crc(crc, chunk);
                    if (head.Length <= HeaderLimit) head.Write(chunk[..(int)Math.Min(count, HeaderLimit + 1 - head.Length)]);
                }
            }

            if (prefix is not null && decoded < prefix.Length) return null;
            if (!deflated.EndedExactlyAtLimit) return null;
            Span<byte> trailer = stackalloc byte[TrailerLength];
            file.ReadExactly(trailer);
            var complete = BinaryPrimitives.ReadUInt32LittleEndian(trailer) == ~crc &&
                           BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]) == (uint)decoded &&
                           file.Position == file.Length;
            return complete ? Identity(head.ToArray()) : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    private static bool SkipMemberHeader(Stream file)
    {
        Span<byte> fixedPart = stackalloc byte[10];
        if (file.ReadAtLeast(fixedPart, fixedPart.Length, false) < fixedPart.Length) return false;
        if (fixedPart[0] != 0x1F || fixedPart[1] != 0x8B || fixedPart[2] != 8 || (fixedPart[3] & 0xE0) != 0) return false;
        var flags = fixedPart[3];
        if ((flags & 0x04) != 0)
        {
            Span<byte> extraLength = stackalloc byte[2];
            file.ReadExactly(extraLength);
            file.Seek(BinaryPrimitives.ReadUInt16LittleEndian(extraLength), SeekOrigin.Current);
        }

        if ((flags & 0x08) != 0 && !SkipZeroTerminated(file)) return false;
        if ((flags & 0x10) != 0 && !SkipZeroTerminated(file)) return false;
        if (file.Position > file.Length) return false;
        return (flags & 0x02) == 0 || HeaderCrcMatches(file);
    }

    private static bool HeaderCrcMatches(Stream file)
    {
        var header = new byte[file.Position];
        Span<byte> stored = stackalloc byte[2];
        file.ReadExactly(stored);
        var end = file.Position;
        file.Seek(0, SeekOrigin.Begin);
        file.ReadExactly(header);
        file.Seek(end, SeekOrigin.Begin);
        return BinaryPrimitives.ReadUInt16LittleEndian(stored) == (ushort)~Crc(0xFFFFFFFFu, header);
    }

    private static bool SkipZeroTerminated(Stream file)
    {
        var value = file.ReadByte();
        while (value > 0) value = file.ReadByte();
        return value == 0;
    }

    private static bool PrefixAgrees(ReadOnlySpan<byte> chunk, byte[] prefix, long offset)
    {
        var length = (int)Math.Min(chunk.Length, prefix.Length - offset);
        return chunk[..length].SequenceEqual(prefix.AsSpan((int)offset, length));
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint CrcEntry(int index)
    {
        var value = (uint)index;
        for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
        return value;
    }

    public static SegmentIdentity? Identity(byte[] text)
    {
        if (text is not { Length: > 0 }) return null;
        var lineEnd = Array.IndexOf(text, (byte)'\n');
        if (lineEnd < 0 || lineEnd >= HeaderLimit) return null;
        var fields = Encoding.UTF8.GetString(text, 0, lineEnd).TrimEnd('\r').Split('\t');
        if (fields.Length < 5 || fields[0] != "H" || !TelemetryService.ValidIdentity(fields[1])) return null;
        if (!int.TryParse(fields[2], out var producer) || !int.TryParse(fields[4], out var segNo)) return null;
        return new SegmentIdentity(fields[1], producer, segNo);
    }

    public static byte[] CompleteLines(byte[] bytes)
    {
        if (bytes is not { Length: > 0 }) return [];
        var end = Array.LastIndexOf(bytes, (byte)'\n');
        return end < 0 ? [] : bytes[..(end + 1)];
    }

    public static byte[] Seal(byte[] text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true)) gzip.Write(text);
        return output.ToArray();
    }
}
