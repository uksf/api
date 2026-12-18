using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;

var segmentsDir = args.Length > 0 ? args[0] : throw new InvalidOperationException("segment directory is required");
var output = args.Length > 1 ? args[1] : throw new InvalidOperationException("output path is required");
var files = Directory.EnumerateFiles(segmentsDir, "*.seg.gz", SearchOption.AllDirectories).ToList();
if (files.Count == 0) throw new InvalidOperationException($"no segments in {segmentsDir}");

var chosen = new Dictionary<string, string>();
foreach (var file in files)
{
    var key = HeaderKey(file);
    if (!chosen.TryGetValue(key, out var current) || new FileInfo(file).Length > new FileInfo(current).Length) chosen[key] = file;
}

var rows = chosen.Values.Order().SelectMany(ReadRows).ToList();
var result = TelemetryStatistics.Build([rows]);
foreach (var stats in result.Players.Values) ClearSentinels(stats);
var json = JsonSerializer.Serialize(
    new { players = result.Players, mission = result.Mission },
    new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    }
);
File.WriteAllText(output, json);
Console.WriteLine($"built {result.Players.Count} players from {chosen.Count} segments ({rows.Count} rows) into {output}");

static string HeaderKey(string file)
{
    using var input = File.OpenRead(file);
    using var gzip = new GZipStream(input, CompressionMode.Decompress);
    using var reader = new StreamReader(gzip);
    var header = reader.ReadLine() ?? throw new InvalidOperationException($"empty segment {file}");
    var fields = header.Split('\t');
    if (fields.Length < 5 || fields[0] != "H") throw new InvalidOperationException($"bad header in {file}");
    return $"{fields[2]}/{fields[4]}";
}

static IEnumerable<TelemetryRow> ReadRows(string file)
{
    using var input = File.OpenRead(file);
    foreach (var row in TelemetryRows.Read(input)) yield return row;
}

static void ClearSentinels(PlayerMissionStats stats)
{
    foreach (var weapon in stats.WeaponBreakdown.Values)
    {
        if (weapon.MinEngagementDistance == double.MaxValue) weapon.MinEngagementDistance = 0;
        foreach (var ammo in weapon.AmmoBreakdown.Values)
            if (ammo.MinEngagementDistance == double.MaxValue)
                ammo.MinEngagementDistance = 0;
    }
}
