using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServersStopAllOutcomeTests : GameServersStopAllTestBase
{
    private readonly DomainGameServer _stored = MainServer();

    public GameServersStopAllOutcomeTests()
    {
        _servers.Add(_stored);
    }

    [Fact]
    public async Task AnExitedProcessIsReportedAsNotSent()
    {
        TestProcess.Sight();

        await MainIsRefused("The server process that the API launched is no longer running.");
    }

    [Fact]
    public async Task AnUnidentifiedProcessIsReportedAsNotSent()
    {
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);

        await MainIsRefused("The server process could not be identified, so no shutdown was sent.");
    }

    [Fact]
    public async Task ARefusedCommandIsReportedAsNotSent()
    {
        TestProcess.Sight(MainProcess);
        _respond = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        await MainIsRefused(
            "The server refused the shutdown command with status 503. The API will try again if the server does not start stopping.",
            MainShutdown
        );
    }

    [Fact]
    public async Task ACommandTimeoutIsReportedAsNotSent()
    {
        TestProcess.Sight(MainProcess);
        _respond = () => throw new TaskCanceledException("late");

        await MainIsRefused(
            "The server did not answer the shutdown command in time. The API will try again if the server does not start stopping.",
            MainShutdown
        );
    }

    [Fact]
    public async Task AConnectionFailureIsReportedAsNotSent()
    {
        TestProcess.Sight(MainProcess);
        _respond = () => throw new HttpRequestException("127.0.0.1 refused");

        await MainIsRefused("The shutdown command could not reach the server. The API will try again if the server does not start stopping.", MainShutdown);
    }

    [Fact]
    public async Task AnUnexpectedCommandFailureIsReportedAsNotSent()
    {
        TestProcess.Sight(MainProcess);
        _respond = () => throw new InvalidOperationException("internal detail");

        await MainIsRefused("The shutdown command failed. The API will try again if the server does not start stopping.", MainShutdown);
    }

    [Fact]
    public async Task ALockReleasedWithinTheWaitStillStopsTheServer()
    {
        TestProcess.Sight(MainProcess);
        var release = new TaskCompletionSource();
        var holder = HoldMainLock(release.Task);

        var stopAll = StopAll(MainServer());
        await Task.WhenAny(stopAll, Task.Delay(TimeSpan.FromMilliseconds(200)));
        release.SetResult();
        var result = await stopAll;
        await holder;

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s1", "Main"));
        result.NotStopped.Should().BeEmpty();
        _posts.Should().Equal(MainShutdown);
    }

    [Fact]
    public async Task ALockHeldPastTheWaitIsRefusedAndTheNextServerStillStops()
    {
        var nextProcess = new TrackedProcess(4102, HeadlessClientStart);
        TestProcess.Sight(MainProcess, nextProcess);
        _servers.Add(Server("s2", "Next", 2313, nextProcess));
        var release = new TaskCompletionSource();
        var holder = HoldMainLock(release.Task);

        var result = await StopAll(MainServer(), Server("s2", "Next", 2313, nextProcess)).WaitAsync(TimeSpan.FromSeconds(30));
        release.SetResult();
        await holder;

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Next"));
        result.NotStopped.Should()
              .Equal(new GameServerStopAllRefused("s1", "Main", "Another operation on this server did not finish in time, so no shutdown was sent."));
        _posts.Should().Equal("http://127.0.0.1:2313/command [\"shutdown\"]");
        _stored.Status.StopPhase.Should().Be(StopPhase.None);
    }

    private Task HoldMainLock(Task release) => _sut.RecordMissionSessionAsync(2303, "another-session", false, null, () => release);
}
