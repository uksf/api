using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Microsoft.Extensions.Configuration;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public class GameServerProcessManagerLaunchTests : GameServerProcessManagerTestBase, IDisposable
{
    private readonly TempDirectory _temp;

    public GameServerProcessManagerLaunchTests() : this(new TempDirectory("uksf-launch-config")) { }

    private GameServerProcessManagerLaunchTests(TempDirectory temp) : base(
        new TelemetryService(
            new TelemetryMemoryIndex(),
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string>
                                              {
                                                  ["Telemetry:StorageRoot"] = temp.Combine("archive"), ["Telemetry:StateRoot"] = temp.Combine("state")
                                              }
                                      )
                                      .Build()
        )
    ) =>
        _temp = temp;

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task LaunchServerAsync_LaunchesProcessAndHCsAndPersists()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            NumberHeadlessClients = 1,
            HeadlessClients = [],
            Status = new GameServerStatus()
        };
        _servers.Add(server);
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(server)).Returns("arma3server_x64.exe");
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(server)).Returns("-port=2302");
        _mockHelpers.Setup(x => x.FormatHeadlessClientLaunchArguments(server, 0)).Returns("-port=2302 -client");
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(server)).Returns(_temp.Combine("test_config.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerConfig(server, 40, "mission.Altis.pbo")).Returns("config content");
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(x => x.StartsWith("-port=2302 -uksfTelemetryServer=s1 -uksfTelemetrySlot=dedi -uksfTelemetryLaunch=")),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(1234);
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(x => x.StartsWith(
                                                          "-port=2302 -client -uksfTelemetryServer=s1 -uksfTelemetrySlot=hc-0 -uksfTelemetryLaunch="
                                                      )
                                        ),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(5001);
        _mockProcessUtilities.Setup(x => x.FindProcessById(5001)).Returns(Process.GetCurrentProcess());

        TestProcess.Sight(new TrackedProcess(1234, HeadlessClientStart, "boot", 1), new TrackedProcess(5001, HeadlessClientStart, "boot", 2));

        await _sut.LaunchServerAsync(server, "mission.Altis.pbo", "user1", 40);

        server.ProcessId.Should().Be(1234);
        server.Status.Launching.Should().BeTrue();
        server.Status.MaxPlayers.Should().Be("40");
        server.Status.Mission.Should().Be("mission");
        server.Status.Map.Should().Be("Altis");
        server.LaunchedBy.Should().Be("user1");
        server.HeadlessClients.Select(x => x.ProcessId).Should().Contain(5001);
        _mockContext.Verify(x => x.Update(server.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Exactly(2));
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Once);
    }

    [Fact]
    public async Task LaunchServerAsync_ClearsStaleHeadlessClientsBeforeRelaunch()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            NumberHeadlessClients = 1,
            HeadlessClients = [new(9999, HeadlessClientStart)],
            Status = new GameServerStatus()
        };
        _servers.Add(server);
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(server)).Returns("arma3server_x64.exe");
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(server)).Returns("-port=2302");
        _mockHelpers.Setup(x => x.FormatHeadlessClientLaunchArguments(server, 0)).Returns("-port=2302 -client");
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(server)).Returns(_temp.Combine("test_config.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerConfig(server, 40, "mission.Altis.pbo")).Returns("config content");
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(x => x.StartsWith("-port=2302 -uksfTelemetryServer=s1 -uksfTelemetrySlot=dedi -uksfTelemetryLaunch=")),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(1234);
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(x => x.StartsWith(
                                                          "-port=2302 -client -uksfTelemetryServer=s1 -uksfTelemetrySlot=hc-0 -uksfTelemetryLaunch="
                                                      )
                                        ),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(5001);
        _mockProcessUtilities.Setup(x => x.FindProcessById(5001)).Returns(Process.GetCurrentProcess());

        TestProcess.Sight(new TrackedProcess(1234, HeadlessClientStart, "boot", 1), new TrackedProcess(5001, HeadlessClientStart, "boot", 2));

        await _sut.LaunchServerAsync(server, "mission.Altis.pbo", "user1", 40);

        server.HeadlessClients.Select(x => x.ProcessId).Should().BeEquivalentTo([5001]);
    }

    [Fact]
    public async Task LaunchServerAsync_WhenMissionNameHasNoPboExtension_StillParsesMap()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            NumberHeadlessClients = 0,
            HeadlessClients = [],
            Status = new GameServerStatus()
        };
        _servers.Add(server);
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(server)).Returns("arma3server_x64.exe");
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(server)).Returns("-port=2302");
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(server)).Returns(_temp.Combine("test_config.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerConfig(server, 40, "mission.Altis")).Returns("config content");
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(x => x.StartsWith("-port=2302 -uksfTelemetryServer=s1 -uksfTelemetrySlot=dedi -uksfTelemetryLaunch=")),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(1234);

        await _sut.LaunchServerAsync(server, "mission.Altis", "user1", 40);

        server.Status.Mission.Should().Be("mission");
        server.Status.Map.Should().Be("Altis");
        server.ProcessId.Should().Be(1234);
        hostReads.Should().BeEmpty();
    }
}
