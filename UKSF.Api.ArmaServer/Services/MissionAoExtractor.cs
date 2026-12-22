using System.Text.RegularExpressions;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public record MissionAoInput(string Terrain, DomainTerrain TerrainRecord, SqmClassNode Sqm, string WarnoText, MissionAo OperationAo = null);

public record MissionAoSourceStep(string Name, Func<MissionAoInput, IEnumerable<MissionAo>> Candidates);

public static partial class MissionAoExtractor
{
    private static readonly MissionAoSourceStep[] PrimarySteps =
    [
        new("mission marker", FromAoMarker),
        new("WARNO grid", FromWarnoGrid),
        new("WARNO places", FromWarnoPlaces),
        new("player starts", FromPlayerStarts)
    ];

    private static readonly MissionAoSourceStep[] FallbackSteps = [new("same operation", FromOperation), new("terrain", FromTerrain)];

    public static MissionAo Extract(MissionAoInput input, DateTime now) => Extract(input, now, []);

    public static MissionAo Extract(MissionAoInput input, DateTime now, List<string> failures) =>
        Primary(input, now, failures) ?? Fallback(input, now, failures);

    public static MissionAo Primary(MissionAoInput input, DateTime now, List<string> failures) => First(PrimarySteps, input, now, failures);

    public static MissionAo Fallback(MissionAoInput input, DateTime now, List<string> failures) => First(FallbackSteps, input, now, failures);

    private static MissionAo First(MissionAoSourceStep[] steps, MissionAoInput input, DateTime now, List<string> failures)
    {
        foreach (var step in steps)
        {
            try
            {
                foreach (var candidate in step.Candidates(input))
                {
                    candidate.Terrain ??= input.TerrainRecord?.Name ?? input.Terrain;
                    candidate.WorldSize ??= input.TerrainRecord?.WorldSize;
                    candidate.ComputedAt = now;
                    if (MissionAoBounds.IsValid(candidate))
                    {
                        candidate.Grid =
                            candidate.Source != MissionAoSource.Terrain &&
                            input.TerrainRecord is { } terrain &&
                            string.Equals(candidate.Terrain, terrain.Name, StringComparison.OrdinalIgnoreCase)
                                ? MissionAoGrid.Reference(terrain.Grid, terrain.WorldSize, candidate.X, candidate.Y)
                                : null;
                        return candidate;
                    }
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failures.Add($"{step.Name}: {exception.Message}");
            }
        }

        return null;
    }

    private static IEnumerable<MissionAo> FromAoMarker(MissionAoInput input)
    {
        if (input.Sqm is null)
        {
            yield break;
        }

        var markers = MissionSqmPositions.Markers(input.Sqm)
                                         .Where(x => AoWord().IsMatch(x.Name) || AoWord().IsMatch(x.Text))
                                         .OrderByDescending(x => x.Radius.HasValue);
        foreach (var marker in markers)
        {
            var label = AoWord().Replace(marker.Text, "").Trim(' ', '-', ':', '_');
            yield return new MissionAo
            {
                Name = label.Length > 0 ? label : NearestPlace(input.TerrainRecord, marker.X, marker.Y),
                X = marker.X,
                Y = marker.Y,
                Radius = marker.Radius,
                Source = MissionAoSource.MissionMarker
            };
        }
    }

    private static IEnumerable<MissionAo> FromPlayerStarts(MissionAoInput input)
    {
        if (input.Sqm is null)
        {
            yield break;
        }

        var limit = input.TerrainRecord?.WorldSize ?? MissionAoBounds.MaxWorldSize;
        var starts = MissionSqmPositions.PlayerStarts(input.Sqm)
                                        .Where(point => MissionAoBounds.IsInside(point.X, limit) && MissionAoBounds.IsInside(point.Y, limit))
                                        .ToList();
        if (starts.Count == 0)
        {
            yield break;
        }

        var x = starts.Average(point => point.X);
        var y = starts.Average(point => point.Y);
        yield return new MissionAo
        {
            Name = NearestPlace(input.TerrainRecord, x, y),
            X = x,
            Y = y,
            Radius = starts.Max(point => Distance(point.X, point.Y, x, y)),
            Source = MissionAoSource.MissionPlayerStart
        };
    }

    private static IEnumerable<MissionAo> FromOperation(MissionAoInput input)
    {
        if (input.OperationAo is not { } sibling)
        {
            yield break;
        }

        yield return new MissionAo
        {
            Name = sibling.Name,
            X = sibling.X,
            Y = sibling.Y,
            Radius = sibling.Radius,
            Terrain = sibling.Terrain,
            WorldSize = sibling.WorldSize,
            Source = MissionAoSource.SameOperation
        };
    }

    private static IEnumerable<MissionAo> FromTerrain(MissionAoInput input)
    {
        if (input.TerrainRecord is not { } terrain)
        {
            yield break;
        }

        yield return new MissionAo
        {
            Name = terrain.DisplayName ?? input.Terrain ?? terrain.Name,
            X = terrain.WorldSize / 2,
            Y = terrain.WorldSize / 2,
            Radius = terrain.WorldSize / 2,
            Source = MissionAoSource.Terrain
        };
    }

    private static string NearestPlace(DomainTerrain terrain, double x, double y) =>
        terrain?.Places.Where(place => place.Type is not null && place.Type.StartsWith("Name", StringComparison.OrdinalIgnoreCase))
               .MinBy(place => Distance(place.X, place.Y, x, y))
               ?.Name;

    private static double Distance(double x1, double y1, double x2, double y2) => Math.Sqrt(Math.Pow(x1 - x2, 2) + Math.Pow(y1 - y2, 2));

    [GeneratedRegex(@"(?<![A-Za-z])AO(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex AoWord();
}
