using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    public Task HandleLifecycleAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null) =>
        ApplyLifecycleAsync(apiPort, "lifecycle", enqueuedAt, server => RecordPhase(server, data, enqueuedAt ?? DateTime.UtcNow));

    public Task HandleLifecycleProducerAsync(int apiPort, Dictionary<string, object> data, DateTime? enqueuedAt = null) =>
        ApplyLifecycleAsync(apiPort, "lifecycle_producer", enqueuedAt, server => RecordProducer(server, data, enqueuedAt ?? DateTime.UtcNow));

    private Task ApplyLifecycleAsync(int apiPort, string eventName, DateTime? enqueuedAt, Action<DomainGameServer> record) =>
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

                if (PredatesProcess(gameServer, enqueuedAt) || BeforeEpoch(gameServer, enqueuedAt))
                {
                    logger.LogWarning($"Ignoring {eventName} for '{gameServer.Name}': it predates the current mission");
                    return;
                }

                record(gameServer);
                await gameServersContext.Update(gameServer.Id, GameServerUpdates.Lifecycle(gameServer));
                await PushServerUpdateAsync(gameServer);
            }
        );

    internal static void ClearLifecycle(DomainGameServer server, DateTime epoch)
    {
        server.LifecycleGoal = null;
        server.LifecycleGoalAt = null;
        server.LifecyclePhase = null;
        server.LifecyclePhaseAt = null;
        server.LifecycleEpoch = epoch;
        server.LifecyclePhases = [];
        server.LifecycleProducers = [];
    }

    private static bool BeforeEpoch(DomainGameServer server, DateTime? at) => at is { } sent && server.LifecycleEpoch is { } epoch && sent < epoch;

    private static void RecordPhase(DomainGameServer server, IReadOnlyDictionary<string, object> data, DateTime at)
    {
        var goal = data.GetValueOrDefault("goal")?.ToString() ?? "";
        var phase = data.GetValueOrDefault("phase")?.ToString() ?? "";
        if (goal.Length == 0 && phase.Length == 0)
        {
            return;
        }

        server.LifecyclePhases ??= [];
        if (goal.Length > 0 && (server.LifecycleGoalAt is null || at >= server.LifecycleGoalAt))
        {
            server.LifecycleGoal = goal;
            server.LifecycleGoalAt = at;
        }

        if (phase.Length == 0)
        {
            return;
        }

        var current = server.LifecyclePhases.Where(item => item.At <= at).MaxBy(item => item.At);
        if (current is not null && current.Phase == phase)
        {
            return;
        }

        var transitionGoal = goal.Length > 0 ? goal : server.LifecycleGoal ?? "";
        if (server.LifecyclePhases.Any(item => item.Goal == transitionGoal && item.Phase == phase && item.At == at))
        {
            return;
        }

        server.LifecyclePhases.Add(
            new ServerLifecyclePhase
            {
                Goal = transitionGoal,
                Phase = phase,
                At = at
            }
        );
        server.LifecyclePhases.Sort((left, right) => left.At.CompareTo(right.At));
        var latest = server.LifecyclePhases[^1];
        server.LifecyclePhase = latest.Phase;
        server.LifecyclePhaseAt = latest.At;
    }

    private static void RecordProducer(DomainGameServer server, IReadOnlyDictionary<string, object> data, DateTime at)
    {
        var id = ProducerId(data.GetValueOrDefault("id"));
        if (id <= 0)
        {
            return;
        }

        var role = data.GetValueOrDefault("role")?.ToString() ?? "";
        var hasSeal = data.ContainsKey("seal");
        if (role.Length == 0 && !hasSeal)
        {
            return;
        }

        server.LifecycleProducers ??= [];
        var producer = server.LifecycleProducers.FirstOrDefault(item => item.Id == id);
        if (producer is null)
        {
            producer = new ServerLifecycleProducer { Id = id };
            server.LifecycleProducers.Add(producer);
        }

        producer.Role ??= "";
        producer.Seal ??= "";

        if (role.Length > 0 && (producer.Role.Length == 0 || at >= producer.At))
        {
            producer.Role = role;
        }

        if (hasSeal && (producer.Seal.Length == 0 || at >= producer.At))
        {
            producer.Seal = data.GetValueOrDefault("seal")?.ToString() ?? "";
        }

        if (producer.At == default || at >= producer.At)
        {
            producer.At = at;
        }

        server.LifecycleProducers.Sort((left, right) => left.Id.CompareTo(right.Id));
    }

    private static int ProducerId(object value) =>
        value switch
        {
            int number                                          => number,
            long number                                         => (int)number,
            double number                                       => (int)number,
            string text when int.TryParse(text, out var parsed) => parsed,
            _                                                   => 0
        };
}
