using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Parsing;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerEventHandlerTests
{
    private readonly Mock<IGameServerProcessManager> _mockProcessManager = new();
    private readonly Mock<IGameServersContext> _mockContext = new();
    private readonly Mock<IMissionSessionService> _mockMissionSessionService = new();
    private readonly Mock<IPersistenceSessionsService> _mockPersistenceSessionsService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly Mock<INpcBrokerService> _mockNpcBrokerService = new();
    private readonly Mock<IMissionSessionCaptureService> _mockOpSessionCaptureService = new();
    private readonly GameServerEventHandler _sut;

    public GameServerEventHandlerTests()
    {
        _sut = new GameServerEventHandler(
            _mockProcessManager.Object,
            _mockContext.Object,
            _mockMissionSessionService.Object,
            _mockPersistenceSessionsService.Object,
            _mockLogger.Object,
            _mockNpcBrokerService.Object,
            _mockOpSessionCaptureService.Object
        );
    }

    private static GameServerEvent EventFromSqf(string sqfBody, int apiPort = 2303)
    {
        var parsed = (List<object>)SqfNotationParser.ParseAndNormalize(sqfBody);
        return new GameServerEvent
        {
            Type = (string)parsed[0],
            ApiPort = apiPort,
            Data = PersistenceConversionHelpers.ToDict(parsed[1])
        };
    }

    [Fact]
    public async Task HandleEventAsync_NpcRegister_DelegatesToNpcBrokerService()
    {
        var data = new Dictionary<string, object> { { "npcId", "npc1" }, { "sessionId", "sess1" } };
        var evt = new GameServerEvent
        {
            Type = "npc_register",
            ApiPort = 5006,
            Data = data
        };

        await _sut.HandleEventAsync(evt);

        _mockNpcBrokerService.Verify(x => x.HandleRegisterAsync(5006, data), Times.Once);
    }

    [Fact]
    public async Task HandleEventAsync_NpcTurn_DelegatesToNpcBrokerService()
    {
        var data = new Dictionary<string, object>
        {
            { "npcId", "npc1" },
            { "turnId", "t1" },
            { "newTurns", new List<object>() }
        };
        var evt = new GameServerEvent
        {
            Type = "npc_turn",
            ApiPort = 5006,
            Data = data
        };

        await _sut.HandleEventAsync(evt);

        _mockNpcBrokerService.Verify(x => x.HandleTurnAsync(5006, data), Times.Once);
    }

    [Fact]
    public async Task HandleEventAsync_MissionEnded_CallsNpcBrokerHandleMissionEnded()
    {
        var data = new Dictionary<string, object> { { "sessionId", "sess1" }, { "duration", "120.5" } };
        var evt = new GameServerEvent
        {
            Type = "mission_ended",
            ApiPort = 2303,
            Data = data
        };

        var gameServer = new DomainGameServer
        {
            Id = "srv1",
            ApiPort = 2303,
            Status = new GameServerStatus()
        };
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(gameServer);
        _mockContext.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>())).Returns(Task.CompletedTask);

        await _sut.HandleEventAsync(evt);

        _mockNpcBrokerService.Verify(x => x.HandleMissionEndedAsync("sess1"), Times.Once);
    }
}
