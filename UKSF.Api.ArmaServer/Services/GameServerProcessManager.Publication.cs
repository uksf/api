using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private readonly Lock _countLock = new();
    private long _countReadsStarted;
    private long _countReadRecorded;
    private int _knownInstanceCount;

    public int GetInstanceCount() => ReadInstanceCount().Count;

    internal static int CountInstances(IEnumerable<DomainGameServer> servers) =>
        servers.Sum(server => (server.ProcessId is null ? 0 : 1) + server.HeadlessClients.Count);

    private (List<DomainGameServer> Servers, int Count) ReadInstanceCount()
    {
        var read = Interlocked.Increment(ref _countReadsStarted);
        var servers = gameServersContext.Get().ToList();
        var count = CountInstances(servers);
        lock (_countLock)
        {
            if (read > _countReadRecorded)
            {
                _countReadRecorded = read;
                _knownInstanceCount = count;
            }

            return (servers, _knownInstanceCount);
        }
    }

    private async Task<List<DomainGameServer>> PublishTickInstanceCountAsync()
    {
        var (servers, count) = ReadInstanceCount();
        await serversHub.Clients.All.ReceiveInstanceCount(count);

        return servers;
    }

    public Task PushServerUpdateAsync(DomainGameServer server) => PublishServerAsync(server, GetInstanceCount());

    private Task PublishWithKnownCountAsync(DomainGameServer server) => PublishServerAsync(server, KnownInstanceCount());

    private int KnownInstanceCount()
    {
        lock (_countLock) return _knownInstanceCount;
    }

    private void NoteInstancesRemoved(int removed)
    {
        if (removed <= 0) return;
        lock (_countLock) _knownInstanceCount = Math.Max(0, _knownInstanceCount - removed);
    }

    internal static void PopulateServerView(DomainGameServer server, IRptLogService rptLogService, IMissionFileAoService missionFileAoService)
    {
        server.LogSources = rptLogService.GetLogSources(server);
        if (server.Status is not null)
        {
            server.Status.Ao = missionFileAoService.ForRunningServer(server.Status);
        }
    }

    internal static GameServersUpdate BuildServersUpdate(
        List<DomainGameServer> servers,
        int instanceCount,
        IRptLogService rptLogService,
        IMissionFileAoService missionFileAoService,
        IMissionsService missionsService
    )
    {
        foreach (var server in servers)
        {
            PopulateServerView(server, rptLogService, missionFileAoService);
        }

        return new GameServersUpdate
        {
            Servers = servers,
            Missions = missionsService.GetActiveMissions(),
            InstanceCount = instanceCount
        };
    }

    private Task PublishServerAsync(DomainGameServer server, int instanceCount)
    {
        PopulateServerView(server, rptLogService, missionFileAoService);
        return serversHub.Clients.All.ReceiveServerUpdate(new GameServerUpdate { Server = server.WithoutSecrets(), InstanceCount = instanceCount });
    }

    public Task PushAllServersUpdateAsync()
    {
        var (servers, count) = ReadInstanceCount();
        var update = BuildServersUpdate(servers, count, rptLogService, missionFileAoService, missionsService);
        update.Servers = update.Servers.Select(server => server.WithoutSecrets()).ToList();
        return serversHub.Clients.All.ReceiveServersUpdate(update);
    }
}
