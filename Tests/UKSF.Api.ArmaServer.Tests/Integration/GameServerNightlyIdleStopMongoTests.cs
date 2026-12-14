using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Processes;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerNightlyIdleStopMongoTests : GameServerMongoHarness
{
    private readonly List<RecordedRequest> _requests = [];
    private readonly PollHandler _handler;

    public GameServerNightlyIdleStopMongoTests()
    {
        _handler = new PollHandler(async request =>
            {
                _requests.Add(
                    new RecordedRequest(
                        request.Method.Method,
                        request.RequestUri?.ToString(),
                        request.Content is null ? "" : await request.Content.ReadAsStringAsync()
                    )
                );
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[[\"players\",[]]]") };
            }
        );
    }

    [Fact]
    public async Task Cleanup_AfterAHeartbeatAddsAPlayer_DoesNotStopOrKill()
    {
        var process = Process.GetCurrentProcess();
        var context = new Preview(Database);
        var server = await AddTracked(
            context,
            "Night",
            2303,
            process,
            new GameServerStatus
            {
                Running = true,
                Players = [],
                CurrentMissionSessionId = "mission-night"
            }
        );
        var processes = Owned(process);
        var manager = CreateManager(context, processes.Object, Http(), skipStatusPoll: true);

        await manager.HandleServerStatusAsync(2303, new Dictionary<string, object> { ["players"] = new List<object> { "Ada" } });
        context.HideLatestPlayersFromPreview();
        await CreateCleanup(manager, context).Run();

        _requests.Should().BeEmpty();
        processes.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(process.Id);
        stored.Status.StopPhase.Should().Be(StopPhase.None);
        stored.Status.Players.Should().Equal("Ada");
    }

    [Fact]
    public async Task Cleanup_WhenTheRowHasNoMission_DoesNotStopOrKill()
    {
        var context = CreateContext();
        var server = await AddTracked(context, "Night", 2304, null, new GameServerStatus { Running = true, Players = [] });
        var processes = new Mock<IProcessUtilities>();
        var manager = CreateManager(context, processes.Object, Http(), skipStatusPoll: true);

        await CreateCleanup(manager, context).Run();

        _requests.Should().BeEmpty();
        processes.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(4242);
        stored.Status.Running.Should().BeTrue();
        stored.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task Cleanup_WhenTheRowIsAlreadyStopping_DoesNotStopOrKill()
    {
        var process = Process.GetCurrentProcess();
        var context = new Preview(Database);
        var server = await AddTracked(
            context,
            "Night",
            2305,
            process,
            new GameServerStatus
            {
                Running = true,
                Players = [],
                CurrentMissionSessionId = "mission-night",
                StopPhase = StopPhase.Ending
            }
        );
        var processes = Owned(process);
        var manager = CreateManager(context, processes.Object, Http(), skipStatusPoll: true);
        context.HideStopPhaseFromPreview();

        await CreateCleanup(manager, context).Run();

        _requests.Should().BeEmpty();
        processes.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(process.Id);
        stored.Status.StopPhase.Should().Be(StopPhase.Ending);
    }

    [Fact]
    public async Task Cleanup_WhenTheRowIsIdleWithAMission_SendsShutdownAndDoesNotKill()
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = await AddTracked(
            context,
            "Night",
            2306,
            process,
            new GameServerStatus
            {
                Running = true,
                Players = [],
                CurrentMissionSessionId = "mission-night"
            }
        );
        var processes = Owned(process);
        var manager = CreateManager(context, processes.Object, Http(), skipStatusPoll: false);

        await CreateCleanup(manager, context).Run();

        var posts = _requests.Where(request => request.Method == "POST").ToList();
        posts.Should().ContainSingle();
        posts[0].Url.Should().Be("http://127.0.0.1:2306/command");
        posts[0].Body.Should().Be("[\"shutdown\"]");
        processes.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(process.Id);
        stored.Status.StopPhase.Should().Be(StopPhase.Ending);
    }

    private IHttpClientFactory Http()
    {
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler, disposeHandler: false));
        return http.Object;
    }

    private static Mock<IProcessUtilities> Owned(Process process)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        return processes;
    }

    private static async Task<DomainGameServer> AddTracked(GameServersContext context, string name, int port, Process process, GameServerStatus status)
    {
        var server = new DomainGameServer
        {
            Name = name,
            ApiPort = port,
            ProcessId = process?.Id ?? 4242,
            ProcessStartedAt = process is null ? null : TestProcess.StartedAt(process),
            Status = status
        };
        await context.Add(server);
        return server;
    }

    private sealed record RecordedRequest(string Method, string Url, string Body);

    private sealed class Preview : GameServersContext
    {
        private bool _hidePlayers;
        private bool _hidePhase;
        private int _previewReads;

        public Preview(IMongoDatabase database) : base(new MongoCollectionFactory(database), Mock.Of<IEventBus>()) { }

        public void HideLatestPlayersFromPreview() => _hidePlayers = true;

        public void HideStopPhaseFromPreview() => _hidePhase = true;

        public override IEnumerable<DomainGameServer> Get() => base.Get().Select(Hide).ToList();

        public override DomainGameServer GetSingle(string id)
        {
            var server = base.GetSingle(id);
            if (server is null || (!_hidePlayers && !_hidePhase))
            {
                return server;
            }

            return ++_previewReads == 1 ? Hide(server) : server;
        }

        private DomainGameServer Hide(DomainGameServer server)
        {
            if (_hidePlayers)
            {
                server.Status.Players = [];
            }

            if (_hidePhase)
            {
                server.Status.StopPhase = StopPhase.None;
                server.Status.StopPhaseEnteredAt = null;
            }

            return server;
        }
    }
}
