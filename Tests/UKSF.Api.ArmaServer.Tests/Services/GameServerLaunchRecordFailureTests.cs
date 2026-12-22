using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public class GameServerLaunchRecordFailureTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly string StateRoot = Path.Combine(Path.GetTempPath(), "uksf-launch-fail-" + Guid.NewGuid().ToString("N"));
    private readonly string _spool = Path.Combine(Path.GetTempPath(), "uksf-launch-spool-" + Guid.NewGuid().ToString("N"));
    private readonly TempDirectory _temp = new("uksf-launch-fail-config");
    private readonly string _previousSpool = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");

    private readonly Mock<IUksfLogger> _telemetryLogger;

    public GameServerLaunchRecordFailureTests() : this(new Mock<IUksfLogger>()) { }

    private GameServerLaunchRecordFailureTests(Mock<IUksfLogger> telemetryLogger) : base(Telemetry(telemetryLogger.Object))
    {
        _telemetryLogger = telemetryLogger;
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", _spool);
    }

    private static TelemetryService Telemetry(IUksfLogger logger) =>
        new(
            new TelemetryMemoryIndex(),
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string>
                                              {
                                                  ["Telemetry:StateRoot"] = StateRoot, ["Telemetry:StorageRoot"] = StateRoot + "-store"
                                              }
                                      )
                                      .Build(),
            logger: logger
        );

    [Fact]
    public async Task Launch_WhenThePostSpawnRecordWriteFails_KeepsTheProcessTracked()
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
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(server)).Returns(_temp.Combine("launch-fail.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerConfig(server, 40, "mission.Altis.pbo")).Returns("config");
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(args => args.Contains("-uksfTelemetrySlot=dedi")),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Callback(() => BlockLaunchRecord())
                             .Returns(1234);
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        It.Is<string>(args => args.Contains("-uksfTelemetrySlot=hc-0")),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Callback(() => BlockLaunchRecord())
                             .Returns(5001);
        _mockProcessUtilities.Setup(x => x.FindProcessById(5001)).Returns(Process.GetCurrentProcess());

        TestProcess.Sight(new TrackedProcess(1234, HeadlessClientStart, "boot", 1), new TrackedProcess(5001, HeadlessClientStart, "boot", 2));

        await _sut.LaunchServerAsync(server, "mission.Altis.pbo", "user1", 40);

        server.ProcessId.Should().Be(1234);
        server.HeadlessClients.Select(client => client.ProcessId).Should().Contain(5001);
        _mockContext.Verify(x => x.Update(server.Id, It.IsAny<MongoDB.Driver.UpdateDefinition<DomainGameServer>>()), Times.AtLeast(2));
        _telemetryLogger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("launch record")), It.IsAny<Exception>()), Times.AtLeastOnce);
    }

    private static void BlockLaunchRecord()
    {
        if (Directory.Exists(StateRoot)) Directory.Delete(StateRoot, true);
        File.WriteAllText(StateRoot, "blocked");
    }

    public void Dispose()
    {
        _temp.Dispose();
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", _previousSpool);
        if (Directory.Exists(_spool)) Directory.Delete(_spool, true);
        if (Directory.Exists(StateRoot)) Directory.Delete(StateRoot, true);
        if (File.Exists(StateRoot)) File.Delete(StateRoot);
        if (Directory.Exists(StateRoot + "-store")) Directory.Delete(StateRoot + "-store", true);
    }
}
