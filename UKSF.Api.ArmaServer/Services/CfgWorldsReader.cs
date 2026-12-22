using System.Globalization;
using System.Text.RegularExpressions;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static partial class CfgWorldsReader
{
    public static List<DomainTerrain> Read(TextReader reader)
    {
        Dictionary<string, WorldBuilder> worlds = new(StringComparer.OrdinalIgnoreCase);
        var depth = 0;
        var cfgWorldsDepth = -1;
        WorldBuilder world = null;
        PlaceBuilder place = null;
        var inNames = false;
        var inGrid = false;
        GridBuilder zoom = null;
        Match headerAwaitingBrace = null;

        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.Trim();
            var classMatch = ClassHeader().Match(line);
            var header = classMatch.Success && classMatch.Groups["body"].Success ? classMatch :
                headerAwaitingBrace is not null && line.StartsWith('{')          ? headerAwaitingBrace : null;
            headerAwaitingBrace = classMatch.Success && !classMatch.Groups["body"].Success && !line.EndsWith(';') ? classMatch : null;

            if (header is not null)
            {
                var name = header.Groups["name"].Value;
                var parent = header.Groups["parent"].Value;
                if (cfgWorldsDepth < 0 && name.Equals("CfgWorlds", StringComparison.OrdinalIgnoreCase))
                {
                    cfgWorldsDepth = depth;
                }
                else if (cfgWorldsDepth >= 0 && depth == cfgWorldsDepth + 1)
                {
                    world = new WorldBuilder(name, worlds.GetValueOrDefault(parent));
                    worlds[name] = world;
                }
                else if (world is not null && depth == cfgWorldsDepth + 2 && name.Equals("Names", StringComparison.OrdinalIgnoreCase))
                {
                    inNames = true;
                    world.Places = [];
                }
                else if (world is not null && depth == cfgWorldsDepth + 2 && name.Equals("Grid", StringComparison.OrdinalIgnoreCase))
                {
                    inGrid = true;
                    if (parent.Length == 0)
                    {
                        world.OffsetX = 0;
                        world.OffsetY = 0;
                        world.Zoom = null;
                    }
                }
                else if (inNames && depth == cfgWorldsDepth + 3)
                {
                    place = new PlaceBuilder();
                }
                else if (inGrid && depth == cfgWorldsDepth + 3)
                {
                    zoom = new GridBuilder();
                }
            }
            else if (world is not null)
            {
                ReadProperty(line, depth - cfgWorldsDepth, world, place, inGrid, zoom);
            }

            depth += BraceBalance(line);

            if (cfgWorldsDepth >= 0 && depth <= cfgWorldsDepth)
            {
                break;
            }

            if (place is not null && depth == cfgWorldsDepth + 3)
            {
                if (!string.IsNullOrWhiteSpace(place.Name) && place.Position is not null)
                {
                    world!.Places.Add(new TerrainPlace(place.Name, place.Type, place.Position.Value.X, place.Position.Value.Y, place.Radius));
                }

                place = null;
            }

            if (zoom is not null && depth == cfgWorldsDepth + 3)
            {
                if (zoom.IsUsable && (world!.Zoom is null || Math.Abs(zoom.StepX) < Math.Abs(world.Zoom.StepX)))
                {
                    world.Zoom = zoom;
                }

                zoom = null;
            }

            if ((inNames || inGrid) && depth == cfgWorldsDepth + 2)
            {
                inNames = false;
                inGrid = false;
            }

            if (world is not null && depth == cfgWorldsDepth + 1)
            {
                world = null;
            }
        }

        return worlds.Values.Where(x => x.WorldSize > 0)
                     .Select(x => new DomainTerrain
                         {
                             Name = x.Name.ToLowerInvariant(),
                             DisplayName = x.DisplayName,
                             WorldSize = x.WorldSize,
                             Grid = x.Zoom is null
                                 ? null
                                 : new TerrainGrid(
                                     x.OffsetX,
                                     x.OffsetY,
                                     x.Zoom.StepX,
                                     x.Zoom.StepY,
                                     x.Zoom.DigitsX,
                                     x.Zoom.DigitsY
                                 ),
                             Places = x.Places
                         }
                     )
                     .ToList();
    }

    private static void ReadProperty(string line, int relativeDepth, WorldBuilder world, PlaceBuilder place, bool inGrid, GridBuilder zoom)
    {
        var match = Property().Match(line);
        if (!match.Success)
        {
            return;
        }

        var key = match.Groups["key"].Value;
        var value = match.Groups["value"].Value.Trim();
        if (relativeDepth == 2 && key.Equals("mapSize", StringComparison.OrdinalIgnoreCase) && TryNumber(value, out var size))
        {
            world.WorldSize = size;
            return;
        }

        if (relativeDepth == 2 && key.Equals("description", StringComparison.OrdinalIgnoreCase))
        {
            var description = Unquote(value);
            world.DisplayName = description.Length == 0 || description.StartsWith('$') ? null : description;
            return;
        }

        if (inGrid && relativeDepth == 3)
        {
            ReadGridOffset(key, value, world);
            return;
        }

        if (zoom is not null && relativeDepth == 4)
        {
            zoom.Read(key, Unquote(value));
            return;
        }

        if (place is null || relativeDepth != 4)
        {
            return;
        }

        switch (key.ToLowerInvariant())
        {
            case "name":                                                       place.Name = Unquote(value); break;
            case "type":                                                       place.Type = Unquote(value); break;
            case "position":                                                   place.Position = ParsePosition(value); break;
            case "radiusa" or "radiusb" when TryNumber(value, out var radius): place.Radius = Math.Max(place.Radius, radius); break;
        }
    }

    private static void ReadGridOffset(string key, string value, WorldBuilder world)
    {
        if (!TryNumber(value, out var offset))
        {
            return;
        }

        if (key.Equals("offsetX", StringComparison.OrdinalIgnoreCase))
        {
            world.OffsetX = offset;
        }
        else if (key.Equals("offsetY", StringComparison.OrdinalIgnoreCase))
        {
            world.OffsetY = offset;
        }
    }

    private static (double X, double Y)? ParsePosition(string value)
    {
        var parts = value.Trim('{', '}', ' ').Split(',');
        return parts.Length >= 2 && TryNumber(parts[0], out var x) && TryNumber(parts[1], out var y) ? (x, y) : null;
    }

    private static bool TryNumber(string value, out double number) =>
        double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Replace("\"\"", "\"") : value;

    private static int BraceBalance(string line)
    {
        var balance = 0;
        var inString = false;
        foreach (var character in line)
        {
            if (character == '"')
            {
                inString = !inString;
            }
            else if (!inString && character == '{')
            {
                balance++;
            }
            else if (!inString && character == '}')
            {
                balance--;
            }
        }

        return balance;
    }

    [GeneratedRegex(@"^class\s+(?<name>\w+)\s*(?::\s*(?<parent>\w+))?\s*(?<body>\{)?")]
    private static partial Regex ClassHeader();

    [GeneratedRegex(@"^(?<key>\w+)(?:\[\])?\s*=\s*(?<value>.*?);?$")]
    private static partial Regex Property();

    private sealed class WorldBuilder(string name, WorldBuilder parent)
    {
        public string Name { get; } = name;
        public double WorldSize { get; set; } = parent?.WorldSize ?? 0;
        public string DisplayName { get; set; } = parent?.DisplayName;
        public double OffsetX { get; set; } = parent?.OffsetX ?? 0;
        public double OffsetY { get; set; } = parent?.OffsetY ?? 0;
        public GridBuilder Zoom { get; set; } = parent?.Zoom;
        public List<TerrainPlace> Places { get; set; } = parent?.Places ?? [];
    }

    private sealed class GridBuilder
    {
        public double StepX { get; private set; }
        public double StepY { get; private set; }
        public int DigitsX { get; private set; }
        public int DigitsY { get; private set; }
        public bool IsUsable => StepX > 0 && StepY != 0 && DigitsX > 0 && DigitsY > 0;

        public void Read(string key, string value)
        {
            switch (key.ToLowerInvariant())
            {
                case "stepx" when TryNumber(value, out var stepX): StepX = stepX; break;
                case "stepy" when TryNumber(value, out var stepY): StepY = stepY; break;
                case "formatx":                                    DigitsX = DigitCount(value); break;
                case "formaty":                                    DigitsY = DigitCount(value); break;
            }
        }

        private static int DigitCount(string format) => format.Length > 0 && format.All(x => x == '0') ? format.Length : 0;
    }

    private sealed class PlaceBuilder
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public (double X, double Y)? Position { get; set; }
        public double Radius { get; set; }
    }
}
