using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed record TelemetryRow(int Producer, long Time, int Rtt, int Kind, string[] Fields)
{
    public int Order { get; set; }

    private const char ListMark = '\u001e';

    public string Text(int index) => index < Fields.Length ? Fields[index] : "";

    public string Id(int index) => Text(index) is "" or "0:0" ? "" : Text(index);

    public double Number(int index) =>
        double.TryParse(Text(index), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;

    public void CheckLists()
    {
        for (var index = 0; index < Fields.Length; index++) Strings(index);
    }

    public IReadOnlyList<string> Strings(int index)
    {
        var text = Text(index);
        if (text.Length == 0 || text[0] != ListMark) return [];
        try
        {
            using var document = JsonDocument.Parse(text[1..]);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new TelemetryDecodeException("malformed list record field");
            }

            return document.RootElement.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        }
        catch (JsonException exception)
        {
            throw new TelemetryDecodeException($"malformed list record field: {exception.Message}");
        }
    }
}

public sealed class TelemetryDecodeException(string message) : Exception(message);

public static class TelemetryRows
{
    public static IEnumerable<TelemetryRow> Read(byte[] sealedSegment)
    {
        using var input = new MemoryStream(sealedSegment, false);
        foreach (var row in Read(input)) yield return row;
    }

    public static IEnumerable<TelemetryRow> Read(Stream sealedSegment)
    {
        using var gzip = new GZipStream(sealedSegment, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        foreach (var row in Parse(reader)) yield return row;
    }

    public static IEnumerable<TelemetryRow> Parse(TextReader reader)
    {
        var producer = 0;
        var openedDay = 0L;
        var offset = 0L;
        var rtt = 0;
        var time = 0L;
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            switch (fields[0])
            {
                case "H":
                    if (fields.Length < 8) throw new TelemetryDecodeException($"short header ({fields.Length} fields)");
                    producer = RequiredInt(fields[2], "header producer");
                    openedDay = RequiredLong(fields[5], "header opened") / 86_400_000 * 86_400_000;
                    offset = RequiredLong(fields[6], "header offset");
                    rtt = RequiredInt(fields[7], "header rtt");
                    break;
                case "S": time = Stamp(fields, openedDay) + offset; break;
                case "R":
                    if (fields.Length < 2 || !int.TryParse(fields[1], out var kind)) throw new TelemetryDecodeException("malformed record");
                    yield return new TelemetryRow(producer, time, rtt, kind, fields[2..]);
                    break;
            }
        }
    }

    private static int RequiredInt(string text, string name) =>
        int.TryParse(text, out var value) ? value : throw new TelemetryDecodeException($"malformed {name}");

    private static long RequiredLong(string text, string name) =>
        long.TryParse(text, out var value) ? value : throw new TelemetryDecodeException($"malformed {name}");

    private static long Stamp(string[] fields, long openedDay)
    {
        long[] parts;
        try
        {
            parts = fields[1..].Select(long.Parse).ToArray();
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            throw new TelemetryDecodeException($"malformed stamp: {exception.Message}");
        }

        if (parts.Length == 5)
        {
            try
            {
                var day = new DateTimeOffset((int)parts[0], (int)parts[1], (int)parts[2], 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
                return day + parts[3] * 1000 + parts[4];
            }
            catch (ArgumentOutOfRangeException exception)
            {
                throw new TelemetryDecodeException($"malformed stamp: {exception.Message}");
            }
        }

        if (parts.Length != 4)
        {
            throw new TelemetryDecodeException($"malformed stamp ({parts.Length} fields)");
        }

        return openedDay + ((parts[0] * 60 + parts[1]) * 60 + parts[2]) * 1000 + parts[3];
    }
}
