using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class GameServersKillHttpTests : IAsyncLifetime
{
    private const string CurrentJson = """{"processId":222,"startedAt":"2026-01-02T03:05:00.000Z","bootId":"boot-now","startTicks":20}""";
    private const string StaleJson = """{"processId":111,"startedAt":"2026-01-02T03:04:05.000Z","bootId":"boot-seen","startTicks":10}""";
    private const string Changed = "The processes for 'Main' changed. Reload the page and try again";
    private const string NotAnIdentity = "The kill request was not a process identity";

    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processes = new();

    private readonly DomainGameServer _server = new()
    {
        Id = "s1",
        Name = "Main",
        ProcessId = 222,
        ProcessStartedAt = new DateTime(2026, 1, 2, 3, 5, 0, DateTimeKind.Utc),
        ProcessBootId = "boot-now",
        ProcessStartTicks = 20,
        Status = new GameServerStatus { Running = true }
    };

    private GameServersHttpHost _host;

    public async Task InitializeAsync()
    {
        _servers.Setup(x => x.GetServer("s1")).Returns(_server);
        _host = await GameServersHttpHost.Start(_servers.Object, _processes.Object);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task NoBodyKillsTheCurrentProcess() => await ShouldKill(await Kill(null));

    [Fact]
    public async Task AZeroLengthBodyKillsTheCurrentProcess() => await ShouldKill(await Kill(Json("")));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyThatNamesADifferentProcessIsRefused(bool chunked) => await ShouldRefuse(await Kill(Json(StaleJson), chunked), Changed);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANullBodyIsRefusedWhenAProcessIsRunning(bool chunked) => await ShouldRefuse(await Kill(Json("null"), chunked), Changed);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyThatNamesTheCurrentProcessKillsIt(bool chunked) => await ShouldKill(await Kill(Json(CurrentJson), chunked));

    [Fact]
    public async Task ANullBodyKillsWhenOnlyAHeadlessClientIsLeft()
    {
        _server.ProcessId = null;
        _server.Status = new GameServerStatus();
        _server.HeadlessClients = [new TrackedProcess(5002, DateTime.UnixEpoch, "boot-hc", 101)];

        await ShouldKill(await Kill(Json("null"), true));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("222")]
    [InlineData("\"222\"")]
    [InlineData("[]")]
    [InlineData("{\"processId\":\"main\"}")]
    public async Task JsonThatIsNotAnIdentityIsRefused(string body) => await ShouldRefuse(await Kill(Json(body), true), NotAnIdentity);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedJsonIsRefused(bool chunked)
    {
        var response = await Kill(Json("{\"processId\":"), chunked);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _processes.Verify(x => x.KillServerAsync(It.IsAny<DomainGameServer>(), It.IsAny<bool>()), Times.Never);
    }

    private async Task<HttpResponseMessage> Kill(HttpContent body, bool chunked = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/gameservers/s1/kill") { Content = body };
        request.Headers.Add(RoleHeaderHandler.Header, "SERVERS,ADMIN");
        if (chunked) request.Headers.TransferEncodingChunked = true;
        return await _host.Client.SendAsync(request);
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private async Task ShouldKill(HttpResponseMessage response)
    {
        (await response.Content.ReadAsStringAsync()).Should().Be("");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _processes.Verify(x => x.KillServerAsync(_server, false), Times.Once);
    }

    private async Task ShouldRefuse(HttpResponseMessage response, string reason)
    {
        (await response.Content.ReadAsStringAsync()).Should().Be(reason);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _processes.Verify(x => x.KillServerAsync(It.IsAny<DomainGameServer>(), It.IsAny<bool>()), Times.Never);
    }
}
