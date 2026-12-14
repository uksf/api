using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerStatusWriteMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task Heartbeat_SetsObservedFieldsAndLeavesRenameAndSession()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2404,
            ProcessId = 1,
            Status = new GameServerStatus { Running = true, Players = ["Ada"] }
        };
        await context.Add(server);
        _ = context.GetSingle(server.Id);
        await Stored.UpdateOneAsync(
            x => x.Id == server.Id,
            Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed").Set(x => x.Status.CurrentMissionSessionId, "session-kept")
        );
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.HandleServerStatusAsync(2404, new Dictionary<string, object> { ["map"] = "Altis", ["players"] = new List<object> { "Ada" } });

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Name.Should().Be("Renamed");
        stored.Status.CurrentMissionSessionId.Should().Be("session-kept");
        stored.Status.Map.Should().Be("Altis");
    }
}
