using System.IO.Compression;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry;

internal readonly record struct SegmentIdentity(string Run, int Producer, int SegNo);

internal static class TelemetrySegment
{
    internal const int HeaderLimit = 4096;
    internal const long DecodedLimit = 64L * 1024 * 1024;

    public static bool Readable(string path, string run, int producer, int segNo) => Header(path) == new SegmentIdentity(run, producer, segNo);

    public static SegmentIdentity? Header(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            var head = new MemoryStream();
            var buffer = new byte[81920];
            var lineDone = false;
            long decoded = 0;
            int count;
            while ((count = gzip.Read(buffer)) > 0)
            {
                decoded += count;
                if (decoded > DecodedLimit) return null;
                if (lineDone) continue;
                var end = Array.IndexOf(buffer, (byte)'\n', 0, count);
                head.Write(buffer, 0, end < 0 ? count : end + 1);
                lineDone = end >= 0;
                if (head.Length > HeaderLimit) return null;
            }

            return Identity(head.ToArray());
        }
        catch (InvalidDataException)
        {
            return null;
        }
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

    public static bool Begins(string sealedPath, byte[] prefix)
    {
        try
        {
            using var file = File.OpenRead(sealedPath);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            var decoded = new byte[prefix.Length];
            return gzip.ReadAtLeast(decoded, decoded.Length, false) == decoded.Length && decoded.AsSpan().SequenceEqual(prefix);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public static byte[] Seal(byte[] text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true)) gzip.Write(text);
        return output.ToArray();
    }
}
