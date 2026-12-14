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
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length < TrailerLength) return null;
            var head = new MemoryStream();
            var crc = 0xFFFFFFFFu;
            long decoded = 0;
            using (var gzip = new GZipStream(file, CompressionMode.Decompress, true))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = gzip.Read(buffer)) > 0)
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
            Span<byte> trailer = stackalloc byte[TrailerLength];
            file.Seek(-TrailerLength, SeekOrigin.End);
            file.ReadExactly(trailer);
            var complete = BinaryPrimitives.ReadUInt32LittleEndian(trailer) == ~crc && BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]) == (uint)decoded;
            return complete ? Identity(head.ToArray()) : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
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
