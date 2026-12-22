using System.Text;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class MissionAoInputs
{
    public static string TerrainFromMissionFile(string missionName)
    {
        if (string.IsNullOrWhiteSpace(missionName))
        {
            return null;
        }

        var stem = Path.GetFileNameWithoutExtension(missionName);
        var lastDot = stem.LastIndexOf('.');
        return lastDot > 0 ? stem[(lastDot + 1)..].ToLowerInvariant() : null;
    }

    public static string TerrainName(DomainMission mission, IEnumerable<DomainMission> siblings)
    {
        var own = TerrainFromMissionFile(mission.MissionName);
        if (own is not null)
        {
            return own;
        }

        var borrowed = siblings.Select(x => TerrainFromMissionFile(x.MissionName)).Where(x => x is not null).Distinct().Take(2).ToList();
        return borrowed.Count == 1 ? borrowed[0] : null;
    }

    public static SqmClassNode ReadSqm(string pboPath)
    {
        var bytes = PboReader.ReadFile(pboPath, "mission.sqm") ?? throw new InvalidDataException("mission.sqm was not found in the PBO");
        var text = RapDecoder.IsRapified(bytes) ? RapDecoder.ToText(bytes) : Encoding.Latin1.GetString(bytes);
        var root = SqmParser.Parse(text);
        return root.Class("Mission") is null ? throw new InvalidDataException("mission.sqm has no Mission class") : root;
    }

    public static T Attempt<T>(string source, Func<T> read, List<string> failures)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            failures.Add($"{source}: {exception.Message}");
            return default;
        }
    }

    public static MissionAo Keep(MissionAo computed, MissionAo stored, List<string> failures) => failures.Count > 0 && stored is not null ? stored : computed;

    public static bool IsDerivedFromMission(MissionAo ao) => ao is { Source: <= MissionAoSource.MissionPlayerStart };
}
