using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Tests.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Integration;

internal sealed class MissionAoMongoHarness : IDisposable
{
    public const string MissionFile = "op_gliniska.brf_sumava.pbo";
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uksf_mission_ao_").FullName;

    public MissionAoMongoHarness()
    {
        Database = new MongoClient(_runner.ConnectionString).GetDatabase($"ao-{ObjectId.GenerateNewId()}");
        MongoCollectionFactory factory = new(Database);
        EventBus eventBus = new();
        Mock<IVariablesService> variables = new();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(true);
        ExportDir = Directory.CreateDirectory(Path.Combine(_tempDir, "export")).FullName;
        variables.Setup(x => x.GetVariable("SERVER_PATH_CONFIG_EXPORT"))
                 .Returns(new DomainVariableItem { Key = "SERVER_PATH_CONFIG_EXPORT", Item = ExportDir });

        var missionFolder = Directory.CreateDirectory(Path.Combine(_tempDir, "op_gliniska.brf_sumava")).FullName;
        File.WriteAllText(Path.Combine(missionFolder, "mission.sqm"), MissionAoSamples.EdenSqm);
        PboPath = Path.Combine(_tempDir, MissionFile);
        PboWriter.Pack(missionFolder, PboPath, []);
        MissionFiles.Setup(x => x.FindMissionFilePath(MissionFile)).Returns(PboPath);

        Missions = new CampaignMissionsContext(factory, eventBus, variables.Object);
        Terrains = new TerrainsContext(factory, eventBus);
        Service = new MissionAoService(Missions, Terrains, MissionFiles.Object, Logger.Object);
        Gazetteer = new TerrainGazetteer(Terrains, variables.Object, FileAoCache);
    }

    public IMongoDatabase Database { get; }
    public string ExportDir { get; }
    public string PboPath { get; }
    public CampaignMissionsContext Missions { get; }
    public TerrainsContext Terrains { get; }
    public MissionAoService Service { get; }
    public TerrainGazetteer Gazetteer { get; }
    public MissionFileAoCache FileAoCache { get; } = new();
    public Mock<IMissionsService> MissionFiles { get; } = new();
    public Mock<IUksfLogger> Logger { get; } = new();

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_tempDir, true);
    }

    public void RepackMission(string fileName, string content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tempDir, "repacked")).FullName;
        File.WriteAllText(Path.Combine(folder, fileName), content);
        PboWriter.Pack(folder, PboPath, []);
    }

    public async Task PublishExport(string version, string config, int minutesAgo = 0)
    {
        var path = Path.Combine(ExportDir, $"config_{version}.cpp");
        await File.WriteAllTextAsync(path, config);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }

    public async Task<(string WithFile, string WarnoOnly, string Fileless)> SeedOperation()
    {
        var operationId = ObjectId.GenerateNewId().ToString();
        DomainMission withFile = new()
        {
            Title = "Western Shield 1",
            OperationId = operationId,
            MissionName = MissionFile
        };
        DomainMission warnoOnly = new()
        {
            Title = "Western Arrow 1",
            OperationId = operationId,
            Warno = MissionAoSamples.PlaceWarnoDelta
        };
        DomainMission fileless = new() { Title = "Western Arrow 2", OperationId = operationId };
        await Missions.Add(withFile);
        await Missions.Add(warnoOnly);
        await Missions.Add(fileless);
        return (withFile.Id, warnoOnly.Id, fileless.Id);
    }

    public BsonDocument StoredMission(string id) =>
        Database.GetCollection<BsonDocument>("campaignMissions").Find(Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(id))).Single();

    public static bool HasAo(BsonDocument mission) => mission.Contains("ao") && !mission["ao"].IsBsonNull;
}
