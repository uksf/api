using System;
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

public sealed class GameServerNightlyPollDecisionMongoTests : GameServerMongoHarness
{
    private readonly List<RecordedRequest> _requests = [];

    [Fact]
    public async Task Timeout_SendsNothingAndDoesNotKill()
    {
        var outcome = await Decide(_ => throw new TaskCanceledException());

        outcome.Posts.Should().BeEmpty();
        outcome.Gets.Should().ContainSingle().Which.Should().Be("http://127.0.0.1:2330/server");
        outcome.Killed.Should().BeFalse();
        outcome.Stored.Status.StopPhase.Should().Be(StopPhase.None);
        outcome.Stored.ProcessId.Should().Be(outcome.ProcessId);
    }

    [Fact]
    public async Task NonSuccess_SendsNothingAndDoesNotKill()
    {
        var outcome = await Decide(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("down") });

        outcome.Posts.Should().BeEmpty();
        outcome.Gets.Should().ContainSingle().Which.Should().Be("http://127.0.0.1:2330/server");
        outcome.Killed.Should().BeFalse();
        outcome.Stored.Status.StopPhase.Should().Be(StopPhase.None);
        outcome.Stored.ProcessId.Should().Be(outcome.ProcessId);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("[[\"map\",\"Altis\"]]")]
    [InlineData("[[\"players\",[1]]]")]
    [InlineData("[[\"players\",[\"Ada\"]],[\"players\",[]]]")]
    [InlineData("[[\"players\",[]],[\"players\",[]]]")]
    [InlineData("[[\"players\",[]],[\"map\"]]")]
    [InlineData("[[\"players\",[]],5]")]
    [InlineData("[[\"players\",\"none\"]]")]
    public async Task UnconfirmedRoster_SendsNothingAndDoesNotKill(string body)
    {
        var outcome = await Decide(_ => Ok(body));

        outcome.Posts.Should().BeEmpty();
        outcome.Gets.Should().ContainSingle().Which.Should().Be("http://127.0.0.1:2330/server");
        outcome.Killed.Should().BeFalse();
        outcome.Stored.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task PopulatedPoll_WhileTheRowSaysEmpty_SendsNothingAndDoesNotKill()
    {
        var outcome = await Decide(_ => Ok("[[\"players\",[\"Ada\"]]]"), hidePlayers: true);

        outcome.Posts.Should().BeEmpty();
        outcome.Gets.Should().ContainSingle().Which.Should().Be("http://127.0.0.1:2330/server");
        outcome.Killed.Should().BeFalse();
        outcome.Stored.ProcessId.Should().Be(outcome.ProcessId);
        outcome.Stored.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task DisabledOrSkippedPoll_SendsNothingAndDoesNotKill()
    {
        var outcome = await Decide(_ => Ok("[[\"players\",[]]]"), skipStatusPoll: true);

        outcome.Posts.Should().BeEmpty();
        outcome.Gets.Should().BeEmpty();
        outcome.Killed.Should().BeFalse();
        outcome.Stored.Status.StopPhase.Should().Be(StopPhase.None);
        outcome.Stored.Status.Players.Should().BeEmpty();
    }

    [Fact]
    public async Task ConfirmedIdlePoll_SendsShutdownAndDoesNotKill()
    {
        var outcome = await Decide(_ => Ok("[[\"players\",[]],[\"checksIdleShutdown\",true]]"), rowPlayers: ["Ada"]);

        outcome.Posts.Should().ContainSingle();
        outcome.Posts[0].Url.Should().Be("http://127.0.0.1:2330/command");
        outcome.Posts[0].Body.Should().Be("[\"shutdown\",\"idle\"]");
        outcome.Killed.Should().BeFalse();
        outcome.Stored.ProcessId.Should().Be(outcome.ProcessId);
        outcome.Stored.Status.StopPhase.Should().Be(StopPhase.Ending);
    }

    private async Task<Outcome> Decide(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        bool skipStatusPoll = false,
        bool hidePlayers = false,
        List<string> rowPlayers = null
    )
    {
        _requests.Clear();
        var process = Process.GetCurrentProcess();
        var context = hidePlayers ? new EmptyPlayers(Database) : CreateContext();
        var server = await Add(
            context,
            process,
            new GameServerStatus
            {
                Running = true,
                Players = rowPlayers ?? [],
                CurrentMissionSessionId = "mission-night"
            }
        );
        var processes = Owned(process);
        var killed = false;
        processes.Setup(x => x.KillProcess(It.IsAny<Process>())).Callback(() => killed = true);
        var manager = CreateManager(context, processes.Object, Http(respond), skipStatusPoll);

        await CreateCleanup(manager, context).Run();

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        return new Outcome(
            _requests.Where(request => request.Method == "POST").ToList(),
            _requests.Where(request => request.Method == "GET").Select(request => request.Url).ToList(),
            killed,
            stored,
            process.Id
        );
    }

    private IHttpClientFactory Http(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(
                         new PollHandler(async request =>
                             {
                                 _requests.Add(
                                     new RecordedRequest(
                                         request.Method.Method,
                                         request.RequestUri?.ToString(),
                                         request.Content is null ? "" : await request.Content.ReadAsStringAsync()
                                     )
                                 );
                                 return respond(request);
                             }
                         ),
                         disposeHandler: false
                     )
            );
        return http.Object;
    }

    private static Mock<IProcessUtilities> Owned(Process process)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        return processes;
    }

    private static async Task<DomainGameServer> Add(GameServersContext context, Process process, GameServerStatus status)
    {
        var server = new DomainGameServer
        {
            Name = "Night",
            ApiPort = 2330,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process),
            Status = status
        };
        await context.Add(server);
        return server;
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed record RecordedRequest(string Method, string Url, string Body);

    private sealed record Outcome(List<RecordedRequest> Posts, List<string> Gets, bool Killed, DomainGameServer Stored, int ProcessId);

    private sealed class EmptyPlayers : GameServersContext
    {
        public EmptyPlayers(IMongoDatabase database) : base(new MongoCollectionFactory(database), Mock.Of<IEventBus>()) { }

        public override IEnumerable<DomainGameServer> Get() => base.Get().Select(Hide).ToList();

        public override DomainGameServer GetSingle(string id)
        {
            var server = base.GetSingle(id);
            return server is null ? null : Hide(server);
        }

        private static DomainGameServer Hide(DomainGameServer server)
        {
            server.Status.Players = [];
            return server;
        }
    }
}
