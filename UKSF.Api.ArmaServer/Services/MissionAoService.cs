using MongoDB.Driver;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Services;

public record MissionAoBackfillEntry(string MissionId, string Title, string Terrain, MissionAo Ao, List<string> Failures, bool Applied);

public record MissionAoBackfillReport(
    bool DryRun,
    int Missions,
    int WithName,
    int WithPosition,
    int Failed,
    int Terrains,
    Dictionary<string, int> BySource,
    List<MissionAoBackfillEntry> Entries
);

public interface IMissionAoService
{
    MissionAo ComputeForSave(DomainMission mission, MissionAo stored);
    Task RefreshMissionsUsingFile(string fileName);
    Task<MissionAoBackfillReport> Backfill(bool dryRun);
}

public class MissionAoService(ICampaignMissionsContext missionsContext, ITerrainsContext terrainsContext, IMissionsService missionsService, IUksfLogger logger)
    : IMissionAoService
{
    private sealed record Computation(DomainMission Mission, List<DomainMission> Siblings, MissionAoInput Input, List<string> Failures, MissionAo Primary);

    public MissionAo ComputeForSave(DomainMission mission, MissionAo stored)
    {
        try
        {
            var siblings = Siblings(mission, missionsContext.Get(x => x.OperationId == mission.OperationId));
            var computation = Start(mission, siblings, name => terrainsContext.FindFirst(x => x.Name == name));
            var ao = Finish(computation, sibling => MissionAoInputs.IsDerivedFromMission(sibling.Ao) ? sibling.Ao : null);
            return Resolve(computation, ao, stored);
        }
        catch (Exception exception)
        {
            logger.LogWarning($"AO computation failed for mission '{mission.Title}', keeping the stored AO: {exception.Message}");
            return stored;
        }
    }

    public async Task RefreshMissionsUsingFile(string fileName)
    {
        try
        {
            var missions = missionsContext.Get().ToList();
            foreach (var mission in missions.Where(x => string.Equals(x.MissionName, fileName, StringComparison.OrdinalIgnoreCase)))
            {
                var computation = Start(mission, Siblings(mission, missions), TerrainLookup());
                var ao = Finish(computation, sibling => MissionAoInputs.IsDerivedFromMission(sibling.Ao) ? sibling.Ao : null);
                await Apply(mission, Resolve(computation, ao, mission.Ao));
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning($"AO refresh failed for missions using '{fileName}': {exception.Message}");
        }
    }

    public async Task<MissionAoBackfillReport> Backfill(bool dryRun)
    {
        var terrains = terrainsContext.Get().DistinctBy(x => x.Name).ToDictionary(x => x.Name);
        var missions = missionsContext.Get().OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        var computations = missions.ToDictionary(x => x.Id, mission => Start(mission, Siblings(mission, missions), terrains.GetValueOrDefault));
        List<MissionAoBackfillEntry> entries = [];
        foreach (var computation in computations.Values)
        {
            var ao = Finish(computation, sibling => computations[sibling.Id].Primary);
            if (!dryRun)
            {
                ao = Resolve(computation, ao, computation.Mission.Ao);
                await Apply(computation.Mission, ao);
            }

            entries.Add(
                new MissionAoBackfillEntry(computation.Mission.Id, computation.Mission.Title, computation.Input.Terrain, ao, computation.Failures, !dryRun)
            );
        }

        return new MissionAoBackfillReport(
            dryRun,
            missions.Count,
            entries.Count(x => !string.IsNullOrEmpty(x.Ao?.Name)),
            entries.Count(x => x.Ao is not null),
            entries.Count(x => x.Failures.Count > 0),
            terrains.Count,
            entries.GroupBy(x => x.Ao?.Source.ToString() ?? "None").ToDictionary(x => x.Key, x => x.Count()),
            entries
        );
    }

    private Func<string, DomainTerrain> TerrainLookup()
    {
        var terrains = terrainsContext.Get().DistinctBy(x => x.Name).ToDictionary(x => x.Name);
        return terrains.GetValueOrDefault;
    }

    private static List<DomainMission> Siblings(DomainMission mission, IEnumerable<DomainMission> missions) =>
        missions.Where(x => x.OperationId == mission.OperationId && x.Id != mission.Id).OrderBy(x => x.Id, StringComparer.Ordinal).ToList();

    private Computation Start(DomainMission mission, List<DomainMission> siblings, Func<string, DomainTerrain> findTerrain)
    {
        List<string> failures = [];
        var terrain = MissionAoInputs.TerrainName(mission, siblings);
        MissionAoInput input = new(
            terrain,
            MissionAoInputs.Attempt("terrain", () => terrain is null ? null : findTerrain(terrain), failures),
            MissionAoInputs.Attempt("mission file", () => ReadMissionFile(mission.MissionName), failures),
            MissionAoInputs.Attempt("WARNO", () => WarnoText.FromDelta(mission.Warno), failures)
        );
        return new Computation(mission, siblings, input, failures, MissionAoExtractor.Primary(input, DateTime.UtcNow, failures));
    }

    private static MissionAo Finish(Computation computation, Func<DomainMission, MissionAo> siblingAo)
    {
        if (computation.Primary is not null)
        {
            return computation.Primary;
        }

        var terrain = computation.Input.Terrain;
        var operationAo = computation.Siblings.Select(siblingAo).FirstOrDefault(x => x is not null && (terrain is null || x.Terrain == terrain));
        return MissionAoExtractor.Fallback(computation.Input with { OperationAo = operationAo }, DateTime.UtcNow, computation.Failures);
    }

    private MissionAo Resolve(Computation computation, MissionAo computed, MissionAo stored)
    {
        if (computation.Failures.Count > 0)
        {
            logger.LogWarning($"AO sources failed for mission '{computation.Mission.Title}': {string.Join("; ", computation.Failures)}");
        }

        var ao = MissionAoInputs.Keep(computed, stored, computation.Failures);
        if (ao is { Grid: null, Source: not MissionAoSource.Terrain } &&
            computation.Input.TerrainRecord is { } terrain &&
            string.Equals(ao.Terrain, terrain.Name, StringComparison.OrdinalIgnoreCase))
        {
            ao.Grid = MissionAoGrid.Reference(terrain.Grid, terrain.WorldSize, ao.X, ao.Y);
        }

        return ao;
    }

    private Task Apply(DomainMission mission, MissionAo ao) => missionsContext.Update(mission.Id, Builders<DomainMission>.Update.Set(x => x.Ao, ao));

    private ArmaMissions.Services.SqmClassNode ReadMissionFile(string missionName)
    {
        if (string.IsNullOrWhiteSpace(missionName))
        {
            return null;
        }

        var path = missionsService.FindMissionFilePath(missionName) ?? throw new FileNotFoundException($"mission file '{missionName}' was not found");
        return MissionAoInputs.ReadSqm(path);
    }
}
