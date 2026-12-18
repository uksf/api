using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public interface IGameServerProcessManager
{
    Task LaunchServerAsync(DomainGameServer server, string missionName, string launchedBy, int playerCount);
    Task StopServerAsync(DomainGameServer server);
    Task StopIfIdleAsync(string id);
    Task KillServerAsync(DomainGameServer server, bool confirmDataLoss = false);
    List<TrackedProcess> KillAllTargets();
    Task<int> KillAllAsync(IReadOnlyCollection<TrackedProcess> confirmed, bool confirmDataLoss = false);
    int GetInstanceCount();
    Task HandleStopEndingAsync(int apiPort, DateTime? enqueuedAt = null);
    Task HandleStopSavingAsync(int apiPort, DateTime? enqueuedAt = null);
    Task HandleStopDeliveringAsync(int apiPort, DateTime? enqueuedAt = null);
    Task HandleStopStoppingAsync(int apiPort, DateTime? enqueuedAt = null);
    Task<bool> RecordMissionSessionAsync(int apiPort, string sessionId, bool started, DateTime? enqueuedAt, Func<Task> effects);
    Task HandleServerStatusAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null);
    Task HandleLifecycleAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null);
    Task HandleLifecycleProducerAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null);
    Task PushServerUpdateAsync(DomainGameServer server);
    Task PushAllServersUpdateAsync();
    void EnsureMonitorRunning();
}
