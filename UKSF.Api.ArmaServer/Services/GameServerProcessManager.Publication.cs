using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private readonly Lock _countLock = new();
    private long _countReadsStarted;
    private long _countReadRecorded;
    private int _knownInstanceCount;
    private int? _announcedInstanceCount;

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
        if (count != _announcedInstanceCount)
        {
            await serversHub.Clients.All.ReceiveInstanceCount(count);
            _announcedInstanceCount = count;
        }

        return servers;
    }

    public Task PushServerUpdateAsync(DomainGameServer server) => PublishServerAsync(server, GetInstanceCount());

    private Task PublishWithKnownCountAsync(DomainGameServer server) => PublishServerAsync(server, _knownInstanceCount);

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
        var (servers, count) = ReadInstanceCount();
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
            InstanceCount = count
        };
        await serversHub.Clients.All.ReceiveServersUpdate(update);
    }
}
