using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Tests.Services;

public abstract class GameServerProcessManagerTestBase
{
    protected readonly Mock<IGameServersContext> _mockContext = new();
    protected readonly Mock<IGameServerHelpers> _mockHelpers = new();
    protected readonly Mock<IProcessUtilities> _mockProcessUtilities = new();
    protected readonly Mock<IHttpClientFactory> _mockHttpClientFactory = new();
    protected readonly Mock<IHubContext<ServersHub, IServersClient>> _mockServersHub = new();
    protected readonly Mock<IMissionsService> _mockMissionsService = new();
    protected readonly Mock<IRptLogService> _mockRptLogService = new();
    protected readonly Mock<IMissionSessionService> _mockMissionSessionService = new();
    protected readonly Mock<IMissionSessionCaptureService> _mockOpSessionCaptureService = new();
    protected readonly Mock<IVariablesService> _mockVariablesService = new();
    protected readonly Mock<IUksfLogger> _mockLogger = new();
    protected readonly Mock<IMissionFileAoService> _mockMissionFileAo = new();
    protected readonly Mock<IServersClient> _mockServersClient;
    protected readonly GameServerProcessManager _sut;
    protected readonly List<DomainGameServer> _servers = [];
    protected static readonly DateTime HeadlessClientStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    protected GameServerProcessManagerTestBase(TelemetryService telemetry = null)
    {
        var mockClients = new Mock<IHubClients<IServersClient>>();
        _mockServersClient = new Mock<IServersClient>();
        mockClients.Setup(x => x.All).Returns(_mockServersClient.Object);
        _mockServersHub.Setup(x => x.Clients).Returns(mockClients.Object);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<string>()))
                    .Returns<string>(id => _servers.FirstOrDefault(server => server.Id == id) ??
                                           _mockContext.Object.Get()?.FirstOrDefault(server => server.Id == id)
                    );
        _mockContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<DomainGameServer, bool>>>(), It.IsAny<Expression<Func<DomainGameServer, object>>>()))
                    .Returns((Expression<Func<DomainGameServer, bool>> filter, Expression<Func<DomainGameServer, object>> _) =>
                                 _servers.FirstOrDefault(filter.Compile())
                    );
        _mockContext.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>())).Returns(Task.CompletedTask);

        _sut = new GameServerProcessManager(
            _mockContext.Object,
            _mockHelpers.Object,
            _mockProcessUtilities.Object,
            _mockHttpClientFactory.Object,
            _mockServersHub.Object,
            _mockMissionsService.Object,
            _mockRptLogService.Object,
            _mockMissionSessionService.Object,
            _mockOpSessionCaptureService.Object,
            _mockVariablesService.Object,
            _mockLogger.Object,
            _mockMissionFileAo.Object,
            (telemetry ?? new TelemetryService(new TelemetryMemoryIndex(), new ConfigurationBuilder().Build())).Started()
        );
    }
}
