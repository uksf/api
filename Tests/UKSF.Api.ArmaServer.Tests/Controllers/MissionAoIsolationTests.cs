using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaMissions.Models;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class MissionAoIsolationTests
{
    private readonly Mock<ICampaignMissionsContext> _missions = new();
    private readonly Mock<ITerrainsContext> _terrains = new();
    private readonly Mock<IMissionsService> _missionFiles = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly MissionAoService _aoService;

    public MissionAoIsolationTests()
    {
        _missions.Setup(x => x.Get()).Throws(new TimeoutException("mongo down"));
        _missions.Setup(x => x.Get(It.IsAny<Func<DomainMission, bool>>())).Throws(new TimeoutException("mongo down"));
        _terrains.Setup(x => x.FindFirst(It.IsAny<Expression<Func<DomainTerrain, bool>>>(), null)).Throws(new TimeoutException("mongo down"));
        _terrains.Setup(x => x.Get()).Throws(new TimeoutException("mongo down"));
        _aoService = new MissionAoService(_missions.Object, _terrains.Object, _missionFiles.Object, _logger.Object);
    }

    [Fact]
    public async Task A_failing_ao_computation_still_saves_the_mission_and_keeps_the_stored_ao()
    {
        MissionAo stored = new()
        {
            Name = "Kept",
            X = 1,
            Y = 2,
            Source = MissionAoSource.MissionMarker
        };
        Mock<IOperationsContext> operations = new();
        Mock<ICampaignsContext> campaigns = new();
        Mock<IHttpContextService> http = new();
        http.Setup(x => x.UserHasPermission(Permissions.Command)).Returns(true);
        campaigns.Setup(x => x.GetSingle("c1")).Returns(new DomainCampaign { Id = "c1", Status = CampaignStatus.Current });
        operations.Setup(x => x.GetSingle("op1"))
        .Returns(
            new DomainOperation
            {
                Id = "op1",
                CampaignId = "c1",
                Status = OperationStatus.Current
            }
        );
        _missions.Setup(x => x.GetSingle("m1"))
        .Returns(
            new DomainMission
            {
                Id = "m1",
                OperationId = "op1",
                Ao = stored
            }
        );
        BsonDocument saved = null;
        _missions.Setup(x => x.Update("m1", It.IsAny<UpdateDefinition<DomainMission>>()))
                 .Callback<string, UpdateDefinition<DomainMission>>((_, update) => saved = SetFields(update));
        CampaignMissionsController controller = new(
            _missions.Object,
            operations.Object,
            campaigns.Object,
            new Mock<ICampaignMissionsService>().Object,
            _aoService,
            new Mock<IGameServersService>().Object,
            http.Object,
            _logger.Object
        );

        await controller.Post("c1", "op1", new DomainMission { Title = "New", Warno = "GR 010 020" });
        await controller.Put(
            "c1",
            "op1",
            "m1",
            new DomainMission
            {
                Id = "m1",
                Title = "Edited",
                MissionName = "op.altis.pbo"
            }
        );

        _missions.Verify(x => x.Add(It.Is<DomainMission>(m => m.Title == "New" && m.Ao == null)), Times.Once);
        saved["title"].AsString.Should().Be("Edited");
        saved["ao"]["name"].AsString.Should().Be("Kept");
        saved["ao"]["x"].ToDouble().Should().Be(1);
        saved["ao"]["y"].ToDouble().Should().Be(2);
        _logger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("mongo down"))), Times.Exactly(2));
    }

    [Fact]
    public async Task A_failing_ao_refresh_still_completes_the_upload_and_broadcasts()
    {
        Mock<IMissionsService> missionsService = new();
        Mock<IHubContext<ServersHub, IServersClient>> hub = new();
        Mock<IHubClients<IServersClient>> clients = new();
        Mock<IServersClient> client = new();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        clients.Setup(x => x.All).Returns(client.Object);
        client.Setup(x => x.ReceiveMissionsUpdate(It.IsAny<List<MissionFile>>())).Returns(Task.CompletedTask);
        missionsService.Setup(x => x.UploadMissionFile(It.IsAny<IFormFile>())).ReturnsAsync("op.altis.pbo");
        missionsService.Setup(x => x.PatchMissionFile("op.altis.pbo")).ReturnsAsync(new MissionPatchingResult { Reports = [] });
        missionsService.Setup(x => x.GetActiveMissions()).Returns([]);
        DefaultHttpContext context = new();
        context.Request.Form = new FormCollection([], new FormFileCollection { new FormFile(System.IO.Stream.Null, 0, 3, "file", "op.altis.pbo") });
        MissionsController controller = new(missionsService.Object, _aoService, hub.Object, _logger.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = context }
        };

        var result = await controller.UploadMissionFile();

        result.MissionReports.Should().ContainSingle(x => x.Mission == "op.altis.pbo");
        client.Verify(x => x.ReceiveMissionsUpdate(It.IsAny<List<MissionFile>>()), Times.Once);
        _logger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("mongo down"))), Times.Once);
    }

    private static BsonDocument SetFields(UpdateDefinition<DomainMission> update)
    {
        var registry = BsonSerializer.SerializerRegistry;
        return update.Render(new RenderArgs<DomainMission>(registry.GetSerializer<DomainMission>(), registry)).AsBsonDocument["$set"].AsBsonDocument;
    }
}
