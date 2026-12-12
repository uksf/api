using System.Globalization;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Parsing;
using static UKSF.Api.ArmaServer.Converters.PersistenceConversionHelpers;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    public async Task<List<DomainGameServer>> GetAllServerStatusesAsync()
    {
        var gameServers = gameServersContext.Get().ToList();

        if (variablesService.GetFeatureState("SKIP_SERVER_STATUS"))
        {
            return gameServers;
        }

        await Task.WhenAll(gameServers.Select(ReconcileServerSafely));
        return gameServers.Select(server => gameServersContext.GetSingle(server.Id) ?? server).ToList();
    }

    private async Task ReconcileServerSafely(DomainGameServer snapshot)
    {
        try
        {
            await WithCurrentServerAsync(
                snapshot.Id,
                server => server.ProcessId is null ? ResetServerToDeadAsync(server, push: false) : UpdateServerStatus(server),
                waitForLock: false
            );
        }
        catch (Exception exception)
        {
            logger.LogError($"Error reconciling status for server '{snapshot.Name}'", exception);
        }
    }

    public Task HandleStopEndingAsync(int apiPort, DateTime? enqueuedAt = null) =>
        AdvanceStopPhaseAsync(apiPort, StopPhase.Ending, "shutdown_ending", enqueuedAt);

    public Task HandleStopSavingAsync(int apiPort, DateTime? enqueuedAt = null) =>
        AdvanceStopPhaseAsync(apiPort, StopPhase.Saving, "shutdown_saving", enqueuedAt);

    public Task HandleStopDeliveringAsync(int apiPort, DateTime? enqueuedAt = null) =>
        AdvanceStopPhaseAsync(apiPort, StopPhase.Delivering, "shutdown_delivering", enqueuedAt);

    public Task HandleStopStoppingAsync(int apiPort, DateTime? enqueuedAt = null) =>
        AdvanceStopPhaseAsync(apiPort, StopPhase.Stopping, "shutdown_stopping", enqueuedAt);

    private Task AdvanceStopPhaseAsync(int apiPort, StopPhase phase, string eventName, DateTime? enqueuedAt) =>
        WithCurrentServerAsync(
            apiPort,
            eventName,
            async gameServer =>
            {
                if (PredatesProcess(gameServer, enqueuedAt))
                {
                    logger.LogWarning($"Ignoring {eventName} for '{gameServer.Name}': it was sent before the current process started");
                    return;
                }

                var rank = StopPhaseWatchdog.Rank(phase);
                var currentRank = StopPhaseWatchdog.Rank(gameServer.Status.StopPhase);
                if (rank < currentRank || (rank == currentRank && gameServer.Status.StopPhaseEnteredAt is not null))
                {
                    return;
                }

                var now = DateTime.UtcNow;
                gameServer.Status.StopRequestedAt ??= now;
                gameServer.Status.StopPhase = phase;
                gameServer.Status.StopPhaseEnteredAt = now;
                gameServer.Status.KillAllowedAt = StopPhaseWatchdog.KillOfferAt(gameServer.Status);
                await gameServersContext.Replace(gameServer);
                await PushServerUpdateAsync(gameServer);
            }
        );

    public Task HandleServerStatusAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null) =>
        WithCurrentServerAsync(
            apiPort,
            "server_status",
            async gameServer =>
            {
                var noTrackedProcess = gameServer.ProcessId is null && !gameServer.Status.Launching;
                if (gameServer.Status.StopPhase != StopPhase.None || noTrackedProcess || PredatesProcess(gameServer, enqueuedAt))
                {
                    return;
                }

                var status = StatusCache.GetOrAdd(gameServer.Id, _ => gameServer.Status ?? new GameServerStatus());
                var observed = ApplyStatusFields(status, data);

                if (!observed.Contains("players"))
                {
                    logger.LogWarning($"server_status 'players' missing or not a list. Keys: {string.Join(", ", data.Keys)}");
                }

                if (status.StartedAt is null &&
                    data.TryGetValue("uptime", out var uptimeRaw) &&
                    float.TryParse(uptimeRaw?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var startUptime))
                {
                    status.StartedAt = DateTime.UtcNow.AddSeconds(-startUptime);
                    observed.Add("startedAt");
                }

                status.Running = true;
                status.Launching = false;
                status.MaxPlayers = gameServerHelpers.GetMaxPlayerCountFromConfig(gameServer);
                status.LastEventReceived = DateTime.UtcNow;
                observed.Add("lastEventReceived");
                status.CurrentMissionSessionId = gameServer.Status.CurrentMissionSessionId;

                gameServer.Status = status;
                _heartbeatObserved[gameServer.Id] = new HashSet<string>(observed, StringComparer.Ordinal);
                await gameServersContext.Update(gameServer.Id, GameServerStatusObservation.Build(status, observed));
                await PushServerUpdateAsync(gameServersContext.GetSingle(gameServer.Id) ?? gameServer);
            }
        );

    private HashSet<string> ApplyStatusFields(GameServerStatus status, IReadOnlyDictionary<string, object> data)
    {
        var observed = new HashSet<string>(StringComparer.Ordinal);
        if (data.TryGetValue("map", out var map))
        {
            status.Map = map?.ToString();
            observed.Add("map");
        }

        if (data.TryGetValue("mission", out var mission))
        {
            status.Mission = mission?.ToString();
            observed.Add("mission");
        }

        if (data.TryGetValue("players", out var players) && players is List<object> playersList)
        {
            status.Players = playersList.OfType<string>().ToList();
            observed.Add("players");
        }

        if (data.TryGetValue("uptime", out var uptime) &&
            float.TryParse(uptime?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var uptimeValue))
        {
            status.Uptime = uptimeValue;
            status.ParsedUptime = gameServerHelpers.StripMilliseconds(TimeSpan.FromSeconds(uptimeValue)).ToString();
            observed.Add("uptime");
        }

        if (data.TryGetValue("entityCount", out var entityCount) && int.TryParse(entityCount?.ToString(), out var entityCountValue))
        {
            status.EntityCount = entityCountValue;
            observed.Add("entityCount");
        }

        if (data.TryGetValue("aiCount", out var aiCount) && int.TryParse(aiCount?.ToString(), out var aiCountValue))
        {
            status.AiCount = aiCountValue;
            observed.Add("aiCount");
        }

        if (data.TryGetValue("headlessClientCount", out var headlessClientCount) &&
            int.TryParse(headlessClientCount?.ToString(), out var headlessClientCountValue))
        {
            status.HeadlessClientCount = headlessClientCountValue;
            observed.Add("headlessClientCount");
        }

        return observed;
    }

    private async Task UpdateServerStatus(DomainGameServer gameServer)
    {
        if (TryOpenOwnedProcess(gameServer.ServerProcess) is null)
        {
            await HandleProcessGone(gameServer);
            return;
        }

        await PruneDeadHeadlessClients(gameServer);
        var body = await ReadStatusPoll(gameServer);
        if (body is null)
        {
            return;
        }

        Dictionary<string, object> polled;
        try
        {
            polled = ToDict(SqfNotationParser.ParseAndNormalize(body));
        }
        catch (FormatException exception)
        {
            logger.LogWarning($"Failed to parse polled server status SQF for '{gameServer.Name}': {exception.Message}");
            return;
        }

        if (!HasStatusFields(polled))
        {
            logger.LogWarning($"Polled status for '{gameServer.Name}' had no status fields");
            return;
        }

        var observed = ApplyStatusFields(gameServer.Status, polled);
        if (observed.Count == 0)
        {
            logger.LogWarning($"Polled status for '{gameServer.Name}' had no usable status fields");
            return;
        }

        gameServer.Status.MaxPlayers = gameServerHelpers.GetMaxPlayerCountFromConfig(gameServer);
        gameServer.Status.Running = true;
        gameServer.Status.Launching = false;
        OverlayRecentHeartbeat(gameServer, observed);
        await gameServersContext.Update(gameServer.Id, GameServerStatusObservation.Build(gameServer.Status, observed));
    }
}
