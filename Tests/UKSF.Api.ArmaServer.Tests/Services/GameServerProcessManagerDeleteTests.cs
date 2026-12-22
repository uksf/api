using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerDeleteTests : GameServerProcessManagerTestBase, IDisposable
{
    private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"uksf-delete-{Guid.NewGuid():N}.cfg");

    public void Dispose()
    {
        if (File.Exists(_configPath))
        {
            File.Delete(_configPath);
        }
    }

    [Fact]
    public async Task Delete_of_a_tracked_server_is_refused_and_the_row_stays()
    {
        var server = Offline("s1", "Main");
        server.ProcessId = 4242;
        server.ProcessStartedAt = HeadlessClientStart;
        server.ProcessBootId = "boot-a";
        server.ProcessStartTicks = 9;
        _servers.Add(server);

        var act = () => _sut.DeleteServerAsync("s1");

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*Main*");
        _mockContext.Verify(x => x.Delete(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Delete_of_a_server_with_only_headless_clients_is_refused()
    {
        var server = Offline("s1", "Main");
        server.HeadlessClients = [new TrackedProcess(5002, HeadlessClientStart, "boot-a", 101)];
        _servers.Add(server);

        var act = () => _sut.DeleteServerAsync("s1");

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*Main*");
        _mockContext.Verify(x => x.Delete(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Delete_of_a_missing_server_is_refused()
    {
        var act = () => _sut.DeleteServerAsync("missing");

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*no longer exists*");
        _mockContext.Verify(x => x.Delete(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Delete_of_an_offline_server_removes_the_row()
    {
        var server = Offline("s1", "Main");
        _servers.Add(server);
        _mockContext.Setup(x => x.Delete("s1")).Returns(Task.CompletedTask);

        await _sut.DeleteServerAsync("s1");

        _mockContext.Verify(x => x.Delete("s1"), Times.Once);
    }

    [Fact]
    public async Task Delete_waiting_on_a_launch_is_refused()
    {
        var server = Offline("s1", "Main");
        _servers.Add(server);
        _mockContext.Setup(x => x.Get()).Returns(_servers);
        _mockServersClient.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>())).Returns(Task.CompletedTask);
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(server)).Returns("arma3server_x64.exe");
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(server)).Returns("-port=2302");
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(server)).Returns(_configPath);
        _mockHelpers.Setup(x => x.FormatGameServerConfig(server, 10, null)).Returns("config");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        "arma3server_x64.exe",
                                        "-port=2302",
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(() =>
                                 {
                                     entered.TrySetResult();
                                     release.Task.GetAwaiter().GetResult();
                                     return 4242;
                                 }
                             );

        var launch = Task.Run(async () => await _sut.LaunchServerAsync(server, null, null, 10));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var delete = _sut.DeleteServerAsync("s1");
        await Task.Delay(50);
        delete.IsCompleted.Should().BeFalse("delete must wait for the launch lock, not remove the row beside it");

        release.TrySetResult();
        var act = async () => await delete;

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*Main*");
        await launch;
        _mockContext.Verify(x => x.Delete(It.IsAny<string>()), Times.Never);
        _servers.Should().ContainSingle(x => x.Id == "s1");
    }

    private static DomainGameServer Offline(string id, string name) =>
        new()
        {
            Id = id,
            Name = name,
            NumberHeadlessClients = 0,
            HeadlessClients = [],
            Status = new GameServerStatus()
        };
}
