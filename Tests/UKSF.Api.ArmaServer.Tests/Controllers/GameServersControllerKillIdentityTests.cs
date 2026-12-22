using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class GameServersControllerKillIdentityTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private static readonly TrackedProcess Seen = new(111, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), "boot-seen", 10);
    private static readonly TrackedProcess Current = new(222, new DateTime(2026, 1, 2, 3, 5, 0, DateTimeKind.Utc), "boot-now", 20);

    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processes = new();
    private readonly GameServersController _sut;

    public GameServersControllerKillIdentityTests()
    {
        _sut = new GameServersController(
            _servers.Object,
            _processes.Object,
            Mock.Of<IMissionsService>(),
            Mock.Of<IRptLogService>(),
            Mock.Of<IUksfLogger>(),
            Mock.Of<IHttpContextService>(),
            Mock.Of<IGameServerLaunchService>(),
            Mock.Of<IMissionFileAoService>()
        );
        _sut.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    [Fact]
    public async Task Kill_with_no_body_still_kills_the_current_process()
    {
        var server = Running(Current);
        _servers.Setup(x => x.GetServer("s1")).Returns(server);

        await _sut.KillServer("s1");

        _processes.Verify(x => x.KillServerAsync(server, false), Times.Once);
    }

    [Fact]
    public async Task Kill_refuses_a_body_that_names_a_different_process()
    {
        _servers.Setup(x => x.GetServer("s1")).Returns(Running(Current));
        SetBody(Seen);

        var act = () => _sut.KillServer("s1");

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*processes for 'Main' changed*");
        _processes.Verify(x => x.KillServerAsync(It.IsAny<DomainGameServer>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Kill_accepts_a_body_that_names_the_current_process()
    {
        var server = Running(Current);
        _servers.Setup(x => x.GetServer("s1")).Returns(server);
        SetBody(Current);

        await _sut.KillServer("s1");

        _processes.Verify(x => x.KillServerAsync(server, false), Times.Once);
    }

    [Fact]
    public async Task Kill_refuses_a_null_body_when_a_process_is_running()
    {
        _servers.Setup(x => x.GetServer("s1")).Returns(Running(Current));
        SetBody("null");

        var act = () => _sut.KillServer("s1");

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*processes for 'Main' changed*");
        _processes.Verify(x => x.KillServerAsync(It.IsAny<DomainGameServer>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Kill_accepts_a_null_body_when_the_server_has_no_process()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Main",
            HeadlessClients = [new TrackedProcess(5002, DateTime.UnixEpoch, "boot-hc", 101)],
            Status = new GameServerStatus()
        };
        _servers.Setup(x => x.GetServer("s1")).Returns(server);
        SetBody("null");

        await _sut.KillServer("s1");

        _processes.Verify(x => x.KillServerAsync(server, false), Times.Once);
    }

    private void SetBody(TrackedProcess process) => SetBody(JsonSerializer.Serialize(process, Json));

    private void SetBody(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var request = _sut.ControllerContext.HttpContext.Request;
        request.Body = new MemoryStream(bytes);
        request.ContentLength = bytes.Length;
        request.ContentType = "application/json";
    }

    private static DomainGameServer Running(TrackedProcess process) =>
        new()
        {
            Id = "s1",
            Name = "Main",
            ProcessId = process.ProcessId,
            ProcessStartedAt = process.StartedAt,
            ProcessBootId = process.BootId,
            ProcessStartTicks = process.StartTicks,
            Status = new GameServerStatus { Running = true }
        };
}
