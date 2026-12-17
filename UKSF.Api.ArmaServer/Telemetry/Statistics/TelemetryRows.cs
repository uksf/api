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

    public JsonElement List(int index)
    {
        var text = Text(index);
        if (text.Length == 0 || text[0] != ListMark) return JsonDocument.Parse("[]").RootElement;
        return JsonDocument.Parse(text[1..]).RootElement;
    }
}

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
                case "H" when fields.Length >= 8:
                    producer = int.Parse(fields[2]);
                    openedDay = long.Parse(fields[5]) / 86_400_000 * 86_400_000;
                    offset = long.Parse(fields[6]);
                    rtt = int.Parse(fields[7]);
                    break;
                case "S": time = Stamp(fields, openedDay) + offset; break;
                case "R" when fields.Length >= 2 && int.TryParse(fields[1], out var kind):
                    yield return new TelemetryRow(producer, time, rtt, kind, fields[2..]); break;
            }
        }
    }

    private static long Stamp(string[] fields, long openedDay)
    {
        var parts = fields[1..].Select(long.Parse).ToArray();
        if (parts.Length == 5)
        {
            var day = new DateTimeOffset((int)parts[0], (int)parts[1], (int)parts[2], 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            return day + parts[3] * 1000 + parts[4];
        }

        return openedDay + ((parts[0] * 60 + parts[1]) * 60 + parts[2]) * 1000 + parts[3];
    }
}
