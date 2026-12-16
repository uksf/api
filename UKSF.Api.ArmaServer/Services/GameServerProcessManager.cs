using System.Diagnostics;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager(
    IGameServersContext gameServersContext,
    IGameServerHelpers gameServerHelpers,
    IProcessUtilities processUtilities,
    IHttpClientFactory httpClientFactory,
    IHubContext<ServersHub, IServersClient> serversHub,
    IMissionsService missionsService,
    IRptLogService rptLogService,
    IMissionStatsService missionStatsService,
    IMissionSessionCaptureService missionSessionCaptureService,
    IVariablesService variablesService,
    IUksfLogger logger,
    IMissionFileAoService missionFileAoService,
    TelemetryService telemetryService
) : IGameServerProcessManager
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _serverLocks = new();
    private readonly ConcurrentDictionary<string, DateTime> _shutdownSentAt = new();
    private readonly ConcurrentDictionary<string, string> _shutdownCommand = new();
    private int _knownInstanceCount;
    private readonly ConcurrentDictionary<string, bool> _watchdogWarned = new();
    private readonly ConcurrentDictionary<string, bool> _orphanWarned = new();
    private readonly Lock _monitorLock = new();
    private bool _monitorRunning;

    private SemaphoreSlim GetServerLock(string serverId)
    {
        return _serverLocks.GetOrAdd(serverId, _ => new SemaphoreSlim(1, 1));
    }

    private async Task<bool> WithCurrentServerAsync(string serverId, Func<DomainGameServer, Task> action, bool waitForLock = true)
    {
        var serverLock = GetServerLock(serverId);
        if (waitForLock)
        {
            await serverLock.WaitAsync();
        }
        else if (!await serverLock.WaitAsync(0))
        {
            return false;
        }

        try
        {
            var current = gameServersContext.GetSingle(serverId);
            if (current is null)
            {
                return false;
            }

            await action(current);
            return true;
        }
        finally
        {
            serverLock.Release();
        }
    }

    private Task<bool> WithCurrentServerAsync(int apiPort, string eventName, Func<DomainGameServer, Task> action)
    {
        var serverId = gameServersContext.FindFirst(x => x.ApiPort == apiPort)?.Id;
        if (serverId is null)
        {
            logger.LogWarning($"Received {eventName} but no server matches apiPort {apiPort}");
            return Task.FromResult(false);
        }

        return WithCurrentServerAsync(serverId, action);
    }

    public int GetInstanceCount() => _knownInstanceCount = CountInstances(gameServersContext.Get());

    internal static int CountInstances(IEnumerable<DomainGameServer> servers) =>
        servers.Sum(server => (server.ProcessId is null ? 0 : 1) + server.HeadlessClients.Count);

    public Task PushServerUpdateAsync(DomainGameServer server) => PublishServerAsync(server, GetInstanceCount());

    private Task PublishObservedAsync(DomainGameServer server) => PublishServerAsync(server, _knownInstanceCount);

    private async Task PublishServerAsync(DomainGameServer server, int instanceCount)
    {
        server.LogSources = rptLogService.GetLogSources(server);
        if (server.Status is not null)
        {
            server.Status.Ao = missionFileAoService.ForRunningServer(server.Status);
        }

        await serversHub.Clients.All.ReceiveServerUpdate(new GameServerUpdate { Server = server, InstanceCount = instanceCount });
    }

    public async Task PushAllServersUpdateAsync()
    {
        var servers = gameServersContext.Get().ToList();
        foreach (var server in servers)
        {
            server.LogSources = rptLogService.GetLogSources(server);
            if (server.Status is not null)
            {
                server.Status.Ao = missionFileAoService.ForRunningServer(server.Status);
            }
        }

        var update = new GameServersUpdate
        {
            Servers = servers,
            Missions = missionsService.GetActiveMissions(),
            InstanceCount = GetInstanceCount()
        };
        await serversHub.Clients.All.ReceiveServersUpdate(update);
    }

    public async Task LaunchServerAsync(DomainGameServer requested, string missionName, string launchedBy, int playerCount)
    {
        try
        {
            var launched = await WithCurrentServerAsync(requested.Id, server => LaunchCurrentServerAsync(server, missionName, launchedBy, playerCount));
            if (!launched)
            {
                throw new BadRequestException($"Server '{requested.Name}' no longer exists");
            }
        }
        finally
        {
            EnsureMonitorRunning();
        }
    }

    private async Task LaunchCurrentServerAsync(DomainGameServer server, string missionName, string launchedBy, int playerCount)
    {
        if (server.Status.Running || server.Status.Launching || OwnedProcesses.Probe(server.ServerProcess) == OwnedProcessState.Matches)
        {
            throw new BadRequestException($"Server '{server.Name}' is already running");
        }

        if (!Exited(server))
        {
            throw new BadRequestException($"Server '{server.Name}' cannot launch until its previous process PID {server.ProcessId} is proven to have exited");
        }

        if (server.HeadlessClients.FirstOrDefault(headlessClient => !Gone(headlessClient)) is { } surviving)
        {
            throw new BadRequestException(
                $"Server '{server.Name}' cannot launch until its headless client PID {surviving.ProcessId} is proven to have exited. Kill it from the server row"
            );
        }

        await File.WriteAllTextAsync(
            gameServerHelpers.GetGameServerConfigPath(server),
            gameServerHelpers.FormatGameServerConfig(server, playerCount, missionName)
        );

        server.Status = new GameServerStatus { Launching = true };
        server.HeadlessClients = [];

        if (missionName is not null)
        {
            var fileName = Path.GetFileName(missionName);
            var nameWithoutExtension = fileName.EndsWith(".pbo", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
            var lastDot = nameWithoutExtension.LastIndexOf('.');
            if (lastDot > 0)
            {
                server.Status.Mission = nameWithoutExtension[..lastDot];
                server.Status.Map = nameWithoutExtension[(lastDot + 1)..];
            }
            else
            {
                server.Status.Mission = nameWithoutExtension;
            }
        }

        if (launchedBy is not null)
        {
            server.LaunchedBy = launchedBy;
        }

        var executable = gameServerHelpers.GetGameServerExecutablePath(server);
        var launch = telemetryService.Begin(server.Id, executable);
        var dedicated = launch.Start(
            processUtilities,
            executable,
            gameServerHelpers.FormatGameServerLaunchArguments(server),
            ProcessPriorityClass.AboveNormal,
            "dedi"
        );
        server.ProcessId = dedicated.ProcessId;
        SetServerProcess(server, dedicated.Tracked);
        if (dedicated.Tracked is null)
        {
            logger.LogError($"Server '{server.Name}' started as PID {dedicated.ProcessId} but its process identity could not be read");
        }

        await gameServersContext.Update(server.Id, GameServerUpdates.ProcessState(server));

        await Task.Delay(TimeSpan.FromMilliseconds(50));

        for (var index = 0; index < server.NumberHeadlessClients; index++)
        {
            var slot = $"hc-{index}";
            var headless = launch.Start(
                processUtilities,
                executable,
                gameServerHelpers.FormatHeadlessClientLaunchArguments(server, index),
                ProcessPriorityClass.AboveNormal,
                slot
            );
            if (OwnedProcesses.Held(headless) is { } held)
            {
                server.HeadlessClients.Add(held);
            }

            if (headless.Tracked is null)
            {
                logger.LogError($"Headless client {slot} of '{server.Name}' started as PID {headless.ProcessId} but its identity could not be read");
            }

            await gameServersContext.Update(server.Id, GameServerUpdates.HeadlessClients(server.HeadlessClients));
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        await PushServerUpdateAsync(server);
    }

    private static void SetServerProcess(DomainGameServer server, TrackedProcess tracked)
    {
        server.ProcessStartedAt = tracked?.StartedAt;
        server.ProcessBootId = tracked?.BootId;
        server.ProcessStartTicks = tracked?.StartTicks;
    }
}
