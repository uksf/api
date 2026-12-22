using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleIsolationMongoTests : GameServerLifecycleReportHarness
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static TheoryData<string, string> Stalls =>
        new()
        {
            { "lifecycle_goal", "storage" },
            { "lifecycle_goal", "publication" },
            { "lifecycle_phase", "storage" },
            { "lifecycle_phase", "publication" },
            { "lifecycle_participant", "storage" },
            { "lifecycle_participant", "publication" },
            { "lifecycle_producer", "storage" },
            { "lifecycle_producer", "publication" }
        };

    [Theory]
    [MemberData(nameof(Stalls))]
    public async Task StalledReport_DoesNotHoldMissionEndedOrShutdownStopping(string type, string stall)
    {
        var reports = stall == "storage"
            ? new GameServerLifecycleReports(StalledDatabase(), SignalHub(Task.CompletedTask))
            : new GameServerLifecycleReports(Database, StalledHub());
        var harness = await Start(reports, "run-a");
        var report = Task.Run(() => harness.Handler.HandleEventAsync(Report(type)));
        (await Task.WhenAny(_stalled.Task, Task.Delay(Patience))).Should().Be(_stalled.Task);

        var ended = harness.Handler.HandleEventAsync(Event("mission_ended", "2026-12-18T18:00:10.000Z", ("sessionId", "run-a")));
        var stopping = harness.Handler.HandleEventAsync(Event("shutdown_stopping", "2026-12-18T18:00:11.000Z", ("saveOutcome", "delivered")));
        var acknowledged = Task.WhenAll(ended, stopping);

        (await Task.WhenAny(acknowledged, Task.Delay(Patience))).Should().Be(acknowledged);
        report.IsCompleted.Should().BeFalse();
        var stored = await Stored.Find(x => x.Id == harness.Server.Id).SingleAsync();
        (stored.Status.CurrentMissionSessionId, stored.LastSaveReport.Outcome).Should().Be((null, "delivered"));

        _release.SetResult(true);
        await report;
    }

    private static GameServerEvent Report(string type) =>
        type switch
        {
            "lifecycle_goal"        => Goal("run-a", 1, "2026-12-18T18:00:01.000Z", "shutdown"),
            "lifecycle_phase"       => Phase("run-a", 2, "2026-12-18T18:00:02.000Z", "shutdown", "admitStop"),
            "lifecycle_participant" => Participant("run-a", 3, "2026-12-18T18:00:03.000Z", "telemetry", "freeze", "done", ""),
            _                       => Producer("run-a", 3, "2026-12-18T18:00:03.000Z", 1, "role", "server")
        };

    private IHubContext<ServersHub, IServersClient> StalledHub()
    {
        var client = new Mock<IServersClient>();
        client.Setup(x => x.ReceiveLifecycleChanged()).Callback(() => _stalled.TrySetResult(true)).Returns(_release.Task);
        var clients = new Mock<IHubClients<IServersClient>>();
        clients.Setup(x => x.All).Returns(client.Object);
        var hub = new Mock<IHubContext<ServersHub, IServersClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        return hub.Object;
    }

    private IMongoDatabase StalledDatabase()
    {
        var cursor = new Mock<IAsyncCursor<ServerLifecycleReport>>();
        cursor.Setup(x => x.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        cursor.Setup(x => x.MoveNext(It.IsAny<CancellationToken>())).Returns(false);
        var collection = new Mock<IMongoCollection<ServerLifecycleReport>>();
        collection.Setup(x => x.FindAsync(
                             It.IsAny<FilterDefinition<ServerLifecycleReport>>(),
                             It.IsAny<FindOptions<ServerLifecycleReport, ServerLifecycleReport>>(),
                             It.IsAny<CancellationToken>()
                         )
                  )
                  .Returns(async () =>
                      {
                          _stalled.TrySetResult(true);
                          await _release.Task;
                          return cursor.Object;
                      }
                  );
        var database = new Mock<IMongoDatabase>();
        database.Setup(x => x.GetCollection<ServerLifecycleReport>(GameServerLifecycleReports.Collection, It.IsAny<MongoCollectionSettings>()))
                .Returns(collection.Object);
        return database.Object;
    }
}
