using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class MissionFileAoServiceTests : IDisposable
{
    private const string FileName = "op_gliniska.brf_sumava.pbo";
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uksf_file_ao_").FullName;
    private readonly Mock<IMissionsService> _missionFiles = new();
    private readonly Mock<ITerrainsContext> _terrains = new();
    private readonly MissionFileAoService _sut;

    public MissionFileAoServiceTests()
    {
        _terrains.Setup(x => x.FindFirst(It.IsAny<Expression<Func<DomainTerrain, bool>>>(), null)).Returns(MissionAoSamples.Terrain());
        _sut = new MissionFileAoService(new MissionFileAoCache(), _missionFiles.Object, _terrains.Object, new Mock<IUksfLogger>().Object);
    }

    public void Dispose()
    {
        Directory.Delete(_tempDir, true);
    }

    private string Pack(string sqm)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tempDir, "src")).FullName;
        File.WriteAllText(Path.Combine(folder, "mission.sqm"), sqm);
        var path = Path.Combine(_tempDir, FileName);
        PboWriter.Pack(folder, path, []);
        _missionFiles.Setup(x => x.FindMissionFilePath(FileName)).Returns(path);
        return path;
    }

    [Fact]
    public void A_mission_file_gives_its_marker_ao_and_is_read_again_only_after_it_changes()
    {
        var path = Pack(MissionAoSamples.EdenSqm);

        var first = _sut.ForFile(FileName);
        var cached = _sut.ForFile(FileName);
        Pack(MissionAoSamples.PlayersOnlySqm);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var changed = _sut.ForFile(FileName);

        first.Should()
        .BeEquivalentTo(
            new
            {
                Name = "Gliniska",
                X = 10732.552,
                Source = MissionAoSource.MissionMarker
            }
        );
        cached.Should().BeSameAs(first);
        changed.Source.Should().Be(MissionAoSource.MissionPlayerStart);
    }

    [Fact]
    public void A_file_without_markers_or_players_falls_back_to_the_terrain()
    {
        Pack("class Mission{class Entities{items=0;};};");

        _sut.ForFile(FileName)
        .Should()
        .BeEquivalentTo(
            new
            {
                X = 10240,
                Y = 10240,
                Radius = 10240,
                Source = MissionAoSource.Terrain
            }
        );
    }

    [Fact]
    public void A_running_server_gets_the_ao_of_its_mission_file_and_a_stopped_one_gets_none()
    {
        Pack(MissionAoSamples.EdenSqm);

        _sut.ForRunningServer(
                new GameServerStatus
                {
                    Running = true,
                    Mission = "op_gliniska",
                    Map = "brf_sumava"
                }
            )
            .Name.Should()
            .Be("Gliniska");
        _sut.ForRunningServer(
                new GameServerStatus
                {
                    Running = false,
                    Mission = "op_gliniska",
                    Map = "brf_sumava"
                }
            )
            .Should()
            .BeNull();
    }

    [Fact]
    public void The_game_servers_response_carries_the_running_mission_ao()
    {
        Pack(MissionAoSamples.EdenSqm);
        Mock<IGameServersService> servers = new();
        servers.Setup(x => x.GetServers())
               .Returns(
                   [
                       new DomainGameServer
                       {
                           Status = new GameServerStatus
                           {
                               Running = true,
                               Mission = "op_gliniska",
                               Map = "brf_sumava"
                           }
                       }
                   ]
               );
        Mock<IMissionsService> missions = new();
        missions.Setup(x => x.GetActiveMissions()).Returns([]);
        GameServersController controller = new(
            servers.Object,
            new Mock<IGameServerProcessManager>().Object,
            missions.Object,
            new Mock<IRptLogService>().Object,
            new Mock<IUksfLogger>().Object,
            new Mock<IHttpContextService>().Object,
            Mock.Of<IGameServerLaunchService>(),
            _sut
        );

        controller.GetGameServers()
        .Servers[0]
        .Status.Ao.Should()
        .BeEquivalentTo(
            new
            {
                Name = "Gliniska",
                Grid = "107 089",
                Source = MissionAoSource.MissionMarker
            }
        );
    }
}
