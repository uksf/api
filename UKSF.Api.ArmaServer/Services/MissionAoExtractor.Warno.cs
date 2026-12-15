using System.Text.RegularExpressions;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static partial class MissionAoExtractor
{
    private static IEnumerable<MissionAo> FromWarnoGrid(MissionAoInput input)
    {
        if (input.TerrainRecord is not { Grid: { } grid } terrain)
        {
            yield break;
        }

        foreach (Match match in GridReference().Matches(input.WarnoText ?? ""))
        {
            var digits = string.Concat(match.Groups["digits"].Value.Where(character => !char.IsWhiteSpace(character)));
            if (MissionAoGrid.CellCentre(grid, terrain.WorldSize, digits) is not { } point)
            {
                continue;
            }

            yield return new MissionAo
            {
                Name = NearestPlace(terrain, point.X, point.Y),
                X = point.X,
                Y = point.Y,
                Source = MissionAoSource.WarnoGrid
            };
        }
    }

    private static IEnumerable<MissionAo> FromWarnoPlaces(MissionAoInput input)
    {
        if (input.TerrainRecord is null || string.IsNullOrWhiteSpace(input.WarnoText))
        {
            yield break;
        }

        var mentioned = PlaceNameMatcher.Mentioned(input.TerrainRecord.Places, MissionSection(input.WarnoText));
        if (mentioned.Count == 0)
        {
            mentioned = PlaceNameMatcher.Mentioned(input.TerrainRecord.Places, input.WarnoText);
        }

        if (mentioned.Count == 0)
        {
            yield break;
        }

        var x = mentioned.Average(place => place.X);
        var y = mentioned.Average(place => place.Y);
        yield return new MissionAo
        {
            Name = mentioned[0].Name,
            X = x,
            Y = y,
            Radius = mentioned.Max(place => Distance(place.X, place.Y, x, y) + place.Radius),
            Source = MissionAoSource.WarnoPlace
        };
    }

    private static string MissionSection(string text)
    {
        var heading = MissionHeading().Match(text);
        if (!heading.Success)
        {
            return "";
        }

        var rest = text[(heading.Index + heading.Length)..];
        var next = NextHeading().Match(rest);
        return next.Success ? rest[..next.Index] : rest;
    }

    [GeneratedRegex(
        @"\b(?:GR|grid(?:\s*ref(?:erence)?)?)\s*:?\s*(?<digits>[0-9]{5}\s?[0-9]{5}|[0-9]{4}\s?[0-9]{4}|[0-9]{3}\s?[0-9]{3})\b",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex GridReference();

    [GeneratedRegex(@"^\s*mission\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex MissionHeading();

    [GeneratedRegex(@"^\s*(?:orders|css|execution|general som|likely taskings)\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex NextHeading();
}
