using System.Globalization;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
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
                if (gameServer.ProcessId is null && !gameServer.Status.Launching)
                {
                    logger.LogWarning($"Ignoring {eventName} for '{gameServer.Name}': no process is tracked");
                    return;
                }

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
                await gameServersContext.Update(gameServer.Id, GameServerUpdates.StopState(gameServer.Status));
                await PushServerUpdateAsync(gameServer);
            }
        );

    public async Task HandleServerStatusAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null)
    {
        DomainGameServer observedRow = null;
        await WithCurrentServerAsync(
            apiPort,
            "server_status",
            async gameServer =>
            {
                var noTrackedProcess = gameServer.ProcessId is null && !gameServer.Status.Launching;
                if (gameServer.Status.StopPhase != StopPhase.None || noTrackedProcess || PredatesProcess(gameServer, enqueuedAt))
                {
                    return;
                }

                var status = gameServer.Status;
                var observed = ApplyStatusFields(status, data);
                if (!observed.Contains("players"))
                {
                    logger.LogWarning($"server_status 'players' missing or not a list. Keys: {string.Join(", ", data.Keys)}");
                }

                if (status.StartedAt is null && observed.Contains("uptime"))
                {
                    status.StartedAt = DateTime.UtcNow.AddSeconds(-status.Uptime);
                    observed.Add("startedAt");
                }

                status.Running = true;
                status.Launching = false;
                status.MaxPlayers = gameServerHelpers.GetMaxPlayerCountFromConfig(gameServer);
                status.LastEventReceived = DateTime.UtcNow;
                await gameServersContext.Update(gameServer.Id, GameServerUpdates.Observed(status, observed));
                observedRow = gameServersContext.GetSingle(gameServer.Id);
            }
        );
        if (observedRow is not null)
        {
            await PublishWithKnownCountAsync(observedRow);
        }
    }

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
}
