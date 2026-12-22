using System;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class CampaignMissionFieldWriteTests
{
    private static readonly DateTime LiveLaunch = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime Scheduled = new(2026, 6, 13, 18, 0, 0, DateTimeKind.Utc);
    private const string FormServer = "507f1f77bcf86cd799439011";
    private const string LiveServer = "507f1f77bcf86cd799439012";
    private const string OldServer = "507f1f77bcf86cd799439013";

    [Fact]
    public async Task Put_keeps_server_owned_fields()
    {
        var stored = LiveMission();
        var missions = new Mock<ICampaignMissionsContext>();
        missions.Setup(x => x.GetSingle("m1")).Returns(stored);
        missions.Setup(x => x.Replace(It.IsAny<DomainMission>())).Callback<DomainMission>(incoming => Copy(stored, incoming));
        missions.Setup(x => x.Update("m1", It.IsAny<UpdateDefinition<DomainMission>>()))
                .Callback<string, UpdateDefinition<DomainMission>>((_, update) => Apply(stored, update));
        var ao = new MissionAo
        {
            Name = "Lipová",
            X = 1,
            Y = 2,
            Source = MissionAoSource.WarnoPlace
        };
        var aoService = new Mock<IMissionAoService>();
        aoService.Setup(x => x.ComputeForSave(It.IsAny<DomainMission>(), It.IsAny<MissionAo>())).Returns(ao);
        var controller = Controller(missions, aoService);
        DomainMission payload = new()
        {
            Id = "m1",
            Title = "New title",
            ScheduledTime = Scheduled,
            ServerId = FormServer,
            MissionName = "form.pbo",
            Warno = "new warno",
            AutoLaunch = true,
            SessionId = null,
            Status = MissionStatus.Scheduled,
            LaunchedServerId = null,
            LaunchedMission = null,
            LaunchedAt = null
        };

        await controller.Put("c1", "op1", "m1", payload);

        stored.Title.Should().Be("New title");
        stored.ScheduledTime.Should().Be(Scheduled);
        stored.ServerId.Should().Be(FormServer);
        stored.MissionName.Should().Be("form.pbo");
        stored.Warno.Should().Be("new warno");
        stored.AutoLaunch.Should().BeTrue();
        stored.Ao.Name.Should().Be("Lipová");
        stored.Ao.X.Should().Be(1);
        stored.Ao.Y.Should().Be(2);
        stored.Ao.Source.Should().Be(MissionAoSource.WarnoPlace);
        stored.SessionId.Should().Be("sess-live");
        stored.Status.Should().Be(MissionStatus.Complete);
        stored.LaunchedServerId.Should().Be(LiveServer);
        stored.LaunchedMission.Should().Be("live.pbo");
        stored.LaunchedAt.Should().Be(LiveLaunch);
        stored.OperationId.Should().Be("op1");
    }

    [Fact]
    public async Task Launch_write_keeps_a_concurrent_update()
    {
        var stored = LiveMission();
        stored.ServerId = LiveServer;
        stored.MissionName = "live.pbo";
        stored.Warno = "before";
        stored.Status = MissionStatus.Scheduled;
        stored.SessionId = "old-session";
        var held = Copy(new DomainMission(), stored);
        var missions = new Mock<ICampaignMissionsContext>();
        missions.Setup(x => x.Replace(It.IsAny<DomainMission>())).Callback<DomainMission>(incoming => Copy(stored, incoming));
        missions.Setup(x => x.Update(stored.Id, It.IsAny<UpdateDefinition<DomainMission>>()))
                .Callback<string, UpdateDefinition<DomainMission>>((_, update) => Apply(stored, update));
        var launch = new Mock<IGameServerLaunchService>();
        launch.Setup(x => x.LaunchAsync(LiveServer, "live.pbo", "user")).Callback(() => stored.Warno = "saved during launch").ReturnsAsync([]);
        var servers = new Mock<IGameServersService>();
        servers.Setup(x => x.GetServer(LiveServer)).Returns(new DomainGameServer { Name = "Main" });
        var files = new Mock<IMissionsService>();
        files.Setup(x => x.FindMissionFilePath("live.pbo")).Returns("C:/missions/live.pbo");
        var service = new CampaignMissionsService(servers.Object, files.Object, missions.Object, Mock.Of<IIntelPagesContext>(), launch.Object);

        await service.LaunchMissionAsync(held, "user");

        stored.Warno.Should().Be("saved during launch");
        stored.Title.Should().Be("Old");
        stored.LaunchedServerId.Should().Be(LiveServer);
        stored.LaunchedMission.Should().Be("live.pbo");
        stored.LaunchedAt.Should().NotBeNull();
        stored.SessionId.Should().BeNull();
        stored.Status.Should().Be(MissionStatus.Scheduled);
    }

    private static CampaignMissionsController Controller(Mock<ICampaignMissionsContext> missions, Mock<IMissionAoService> ao)
    {
        var operations = new Mock<IOperationsContext>();
        operations.Setup(x => x.GetSingle("op1"))
        .Returns(
            new DomainOperation
            {
                Id = "op1",
                CampaignId = "c1",
                Title = "Alpha"
            }
        );
        var campaigns = new Mock<ICampaignsContext>();
        campaigns.Setup(x => x.GetSingle("c1")).Returns(new DomainCampaign { Id = "c1", Name = "Storm" });
        var http = new Mock<IHttpContextService>();
        http.Setup(x => x.UserHasPermission(Permissions.Command)).Returns(true);
        return new CampaignMissionsController(
            missions.Object,
            operations.Object,
            campaigns.Object,
            Mock.Of<ICampaignMissionsService>(),
            ao.Object,
            Mock.Of<IGameServersService>(),
            http.Object,
            Mock.Of<IUksfLogger>()
        );
    }

    private static DomainMission LiveMission() =>
        new()
        {
            Id = "m1",
            OperationId = "op1",
            Title = "Old",
            ServerId = OldServer,
            MissionName = "old.pbo",
            Warno = "old warno",
            SessionId = "sess-live",
            Status = MissionStatus.Complete,
            LaunchedServerId = LiveServer,
            LaunchedMission = "live.pbo",
            LaunchedAt = LiveLaunch
        };

    private static DomainMission Copy(DomainMission target, DomainMission source)
    {
        target.Id = source.Id;
        target.OperationId = source.OperationId;
        target.Title = source.Title;
        target.ScheduledTime = source.ScheduledTime;
        target.ServerId = source.ServerId;
        target.MissionName = source.MissionName;
        target.Warno = source.Warno;
        target.AutoLaunch = source.AutoLaunch;
        target.Ao = source.Ao;
        target.SessionId = source.SessionId;
        target.Status = source.Status;
        target.LaunchedServerId = source.LaunchedServerId;
        target.LaunchedMission = source.LaunchedMission;
        target.LaunchedAt = source.LaunchedAt;
        return target;
    }

    private static void Apply(DomainMission stored, UpdateDefinition<DomainMission> update)
    {
        var registry = BsonSerializer.SerializerRegistry;
        var rendered = update.Render(new RenderArgs<DomainMission>(registry.GetSerializer<DomainMission>(), registry));
        foreach (var field in rendered["$set"].AsBsonDocument)
        {
            switch (field.Name)
            {
                case "title":            stored.Title = field.Value.AsString; break;
                case "scheduledTime":    stored.ScheduledTime = field.Value.ToUniversalTime(); break;
                case "serverId":         stored.ServerId = Text(field.Value); break;
                case "missionName":      stored.MissionName = Text(field.Value); break;
                case "warno":            stored.Warno = Text(field.Value); break;
                case "autoLaunch":       stored.AutoLaunch = field.Value.AsBoolean; break;
                case "ao":               stored.Ao = BsonSerializer.Deserialize<MissionAo>(field.Value.AsBsonDocument); break;
                case "launchedServerId": stored.LaunchedServerId = Text(field.Value); break;
                case "launchedMission":  stored.LaunchedMission = Text(field.Value); break;
                case "launchedAt":       stored.LaunchedAt = field.Value.ToUniversalTime(); break;
                case "sessionId":        stored.SessionId = Text(field.Value); break;
                case "status":           stored.Status = (MissionStatus)field.Value.AsInt32; break;
                default:                 throw new InvalidOperationException($"mission write set unexpected field '{field.Name}'");
            }
        }
    }

    private static string Text(BsonValue value) =>
        value.IsBsonNull ? null :
        value.IsObjectId ? value.AsObjectId.ToString() : value.AsString;
}
