using MongoDB.Driver;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Services;

public interface ITerrainGazetteer
{
    Task<int> Import();
}

public class TerrainGazetteer(ITerrainsContext terrainsContext, IVariablesService variablesService, IMissionFileAoCache missionFileAoCache) : ITerrainGazetteer
{
    public async Task<int> Import()
    {
        var root = variablesService.GetVariable("SERVER_PATH_CONFIG_EXPORT").AsString();
        var latest = Directory.Exists(root) ? new DirectoryInfo(root).GetFiles("config_*.cpp").MaxBy(x => x.LastWriteTimeUtc) : null;
        if (latest is null)
        {
            throw new BadRequestException("No config export found");
        }

        List<DomainTerrain> terrains;
        using (var reader = new StreamReader(latest.FullName))
        {
            terrains = CfgWorldsReader.Read(reader);
        }

        foreach (var terrain in terrains)
        {
            await terrainsContext.Upsert(
                x => x.Name == terrain.Name,
                Builders<DomainTerrain>.Update.Set(x => x.DisplayName, terrain.DisplayName)
                                       .Set(x => x.WorldSize, terrain.WorldSize)
                                       .Set(x => x.Grid, terrain.Grid)
                                       .Set(x => x.Places, terrain.Places)
                                       .Set(x => x.SourceFile, latest.Name)
            );
        }

        missionFileAoCache.Clear();
        return terrains.Count;
    }
}
