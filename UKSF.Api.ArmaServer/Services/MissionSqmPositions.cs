using System.Globalization;
using UKSF.Api.ArmaMissions.Services;

namespace UKSF.Api.ArmaServer.Services;

public record SqmMarker(string Name, string Text, double X, double Y, double? Radius);

public record WorldPoint(double X, double Y);

public static class MissionSqmPositions
{
    private const double OriginExclusionMetres = 100;

    public static List<SqmMarker> Markers(SqmClassNode root)
    {
        var mission = PlayableMission(root);
        if (mission is null)
        {
            return [];
        }

        var eden = mission.Descendants.Where(x => x.Value("dataType").Equals("Marker", StringComparison.OrdinalIgnoreCase));
        var legacy = mission.Descendants.Where(x => x.Name.Equals("Markers", StringComparison.OrdinalIgnoreCase)).SelectMany(x => x.Items);
        return eden.Concat(legacy).Select(ToMarker).Where(x => x is not null).ToList();
    }

    public static List<WorldPoint> PlayerStarts(SqmClassNode root)
    {
        var mission = PlayableMission(root);
        if (mission is null)
        {
            return [];
        }

        var eden = mission.Descendants.Where(x => x.Value("dataType").Equals("Object", StringComparison.OrdinalIgnoreCase) && SqmReader.IsPlayableObject(x))
                          .Where(x => !IsHeadlessClient(x.Value("type")))
                          .Select(x => ParsePoint(x.Class("PositionInfo")?.Value("position") ?? ""));
        var legacy = mission.Descendants.Where(x => x.Value("player").StartsWith("PLAY", StringComparison.OrdinalIgnoreCase))
                            .Where(x => !IsHeadlessClient(x.Value("vehicle")))
                            .Select(x => ParsePoint(x.Value("position")));
        return eden.Concat(legacy).Where(x => x is not null && (x.X > OriginExclusionMetres || x.Y > OriginExclusionMetres)).ToList();
    }

    public static WorldPoint ParsePoint(string vector)
    {
        var parts = vector.Trim('{', '}', ' ').Split(',');
        if (parts.Length < 2 || !TryNumber(parts[0], out var x) || !TryNumber(parts[^1], out var y))
        {
            return null;
        }

        return new WorldPoint(x, y);
    }

    private static SqmClassNode PlayableMission(SqmClassNode root) => root.Class("Mission");

    private static bool IsHeadlessClient(string type) => type.Contains("HeadlessClient", StringComparison.OrdinalIgnoreCase);

    private static SqmMarker ToMarker(SqmClassNode node)
    {
        var point = ParsePoint(node.Value("position"));
        if (point is null)
        {
            return null;
        }

        var isArea = node.Value("markerType") is var shape &&
                     (shape.Equals("RECTANGLE", StringComparison.OrdinalIgnoreCase) || shape.Equals("ELLIPSE", StringComparison.OrdinalIgnoreCase));
        double? radius = isArea && TryNumber(node.Value("a"), out var a) && TryNumber(node.Value("b"), out var b) ? Math.Max(a, b) : null;
        return new SqmMarker(node.Value("name"), node.Value("text"), point.X, point.Y, radius);
    }

    private static bool TryNumber(string value, out double number) =>
        double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
}
