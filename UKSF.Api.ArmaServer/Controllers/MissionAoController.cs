using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("campaigns/ao")]
[Permissions(Permissions.Admin)]
public class MissionAoController(IMissionAoService missionAoService, ITerrainGazetteer terrainGazetteer, IUksfLogger logger) : ControllerBase
{
    [HttpPost("backfill")]
    public async Task<MissionAoBackfillReport> Backfill([FromQuery] bool dryRun = true)
    {
        var report = await missionAoService.Backfill(dryRun);
        logger.LogAudit(
            $"Mission AO backfill ({(dryRun ? "dry run" : "applied")}): {report.WithPosition}/{report.Missions} positioned, {report.Failed} with failed sources"
        );
        return report;
    }

    [HttpPost("terrains/import")]
    public async Task<int> ImportTerrains()
    {
        var count = await terrainGazetteer.Import();
        logger.LogAudit($"Imported {count} terrains from the latest config export");
        return count;
    }
}
