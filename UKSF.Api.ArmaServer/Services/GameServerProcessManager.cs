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
    TelemetryService telemetryService
) : IGameServerProcessManager
{
    private readonly ConcurrentDictionary<string, GameServerStatus> StatusCache = new();
    private readonly ConcurrentDictionary<string, HashSet<string>> _heartbeatObserved = new();

    private void ForgetCachedStatus(string id)
    {
        StatusCache.TryRemove(id, out _);
        _heartbeatObserved.TryRemove(id, out _);
    }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _serverLocks = new();
    private readonly ConcurrentDictionary<string, DateTime> _shutdownSentAt = new();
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
        var serverId = gameServersContext.GetSingle(x => x.ApiPort == apiPort)?.Id;
        if (serverId is null)
        {
            logger.LogWarning($"Received {eventName} but no server matches apiPort {apiPort}");
            return Task.FromResult(false);
        }

        return WithCurrentServerAsync(serverId, action);
    }

    public int GetInstanceCount()
    {
        return gameServersContext.Get().Sum(server => (server.ProcessId is null ? 0 : 1) + server.HeadlessClients.Count);
    }

    public async Task PushServerUpdateAsync(DomainGameServer server)
    {
        server.LogSources = rptLogService.GetLogSources(server);
        var update = new GameServerUpdate { Server = server, InstanceCount = GetInstanceCount() };
        await serversHub.Clients.All.ReceiveServerUpdate(update);
    }

    public async Task PushAllServersUpdateAsync()
    {
        var servers = gameServersContext.Get().ToList();
        foreach (var server in servers)
        {
            server.LogSources = rptLogService.GetLogSources(server);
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
        var launched = await WithCurrentServerAsync(requested.Id, server => LaunchCurrentServerAsync(server, missionName, launchedBy, playerCount));
        if (!launched)
        {
            throw new BadRequestException($"Server '{requested.Name}' no longer exists");
        }

        EnsureMonitorRunning();
    }

    private async Task LaunchCurrentServerAsync(DomainGameServer server, string missionName, string launchedBy, int playerCount)
    {
        if (server.Status.Running || server.Status.Launching || TryOpenOwnedProcess(server.ServerProcess) is not null)
        {
            throw new BadRequestException($"Server '{server.Name}' is already running");
        }

        await File.WriteAllTextAsync(
            gameServerHelpers.GetGameServerConfigPath(server),
            gameServerHelpers.FormatGameServerConfig(server, playerCount, missionName)
        );

        server.Status = new GameServerStatus { Launching = true };
        server.HeadlessClients.Clear();
        ForgetCachedStatus(server.Id);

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
        var launch = TelemetryLaunchSession.Begin(server.Id, executable, server.NumberHeadlessClients, telemetryService);
        _telemetryLaunches[server.Id] = launch;
        var launchArguments = launch.Decorate(gameServerHelpers.FormatGameServerLaunchArguments(server), "dedi");
        server.ProcessId = processUtilities.LaunchManagedProcess(executable, launchArguments, ProcessPriorityClass.AboveNormal, launch.Environment);
        server.ProcessStartedAt = Track(server.ProcessId.Value)?.StartedAt;
        await gameServersContext.Replace(server);
        NoteLaunch(launch, "dedi", server.ProcessId.Value, server.ProcessStartedAt);

        await Task.Delay(TimeSpan.FromMilliseconds(50));

        for (var index = 0; index < server.NumberHeadlessClients; index++)
        {
            var slot = $"hc-{index}";
            launchArguments = launch.Decorate(gameServerHelpers.FormatHeadlessClientLaunchArguments(server, index), slot);
            var headlessPid = processUtilities.LaunchManagedProcess(executable, launchArguments, ProcessPriorityClass.AboveNormal, launch.Environment);
            var headlessClient = Track(headlessPid);
            if (headlessClient is not null)
            {
                server.HeadlessClients.Add(headlessClient);
            }

            await gameServersContext.Replace(server);
            NoteLaunch(launch, slot, headlessPid, headlessClient?.StartedAt);
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        await PushServerUpdateAsync(server);
    }

    private void NoteLaunch(TelemetryLaunchSession launch, string slot, int pid, DateTime? startedAt)
    {
        try
        {
            launch.Note(slot, pid, startedAt);
        }
        catch (Exception exception)
        {
            logger.LogError($"Telemetry launch record failed for slot {slot}", exception);
        }
    }
}
