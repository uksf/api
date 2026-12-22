using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;

namespace UKSF.Api.ArmaServer.Services;

public interface IGameServerLifecycleReports
{
    Task StartRunAsync(int apiPort, string run, DateTime at);
    Task<ServerLifecycleReport> RecordAsync(int apiPort, string type, IReadOnlyDictionary<string, object> data, DateTime at);
}

public sealed class GameServerLifecycleReports(IMongoDatabase database, IHubContext<ServersHub, IServersClient> serversHub) : IGameServerLifecycleReports
{
    public const string Collection = "gameServerLifecycleReports";
    public const int DepartedLimit = 20;

    private readonly IMongoCollection<ServerLifecycleReport> _reports = database.GetCollection<ServerLifecycleReport>(Collection);
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _gates = new();

    public Task StartRunAsync(int apiPort, string run, DateTime at) => ApplyAsync(apiPort, run, at, _ => false);

    public Task<ServerLifecycleReport> RecordAsync(int apiPort, string type, IReadOnlyDictionary<string, object> data, DateTime at)
    {
        var run = Text(data, "run");
        var sequence = Number(data.GetValueOrDefault("seq"));
        if (sequence <= 0)
        {
            return Task.FromResult<ServerLifecycleReport>(null);
        }

        return type switch
        {
            "lifecycle_goal"        => ApplyAsync(apiPort, run, at, report => RecordGoal(report, Text(data, "goal"), sequence)),
            "lifecycle_phase"       => ApplyAsync(apiPort, run, at, report => RecordPhase(report, Text(data, "goal"), Text(data, "phase"), sequence, at)),
            "lifecycle_participant" => ApplyAsync(apiPort, run, at, report => RecordParticipant(report, data, sequence)),
            "lifecycle_producer"    => ApplyAsync(apiPort, run, at, report => RecordProducer(report, data, sequence)),
            _                       => Task.FromResult<ServerLifecycleReport>(null)
        };
    }

    private async Task<ServerLifecycleReport> ApplyAsync(int apiPort, string run, DateTime at, Func<ServerLifecycleReport, bool> record)
    {
        if (string.IsNullOrEmpty(run))
        {
            return null;
        }

        var (report, changed) = await StoreAsync(apiPort, run, at, record);
        if (changed)
        {
            await serversHub.Clients.All.ReceiveLifecycleChanged();
        }

        return report;
    }

    private async Task<(ServerLifecycleReport Report, bool Changed)> StoreAsync(int apiPort, string run, DateTime at, Func<ServerLifecycleReport, bool> record)
    {
        var gate = _gates.GetOrAdd(apiPort, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var report = await _reports.Find(x => x.ApiPort == apiPort).FirstOrDefaultAsync();
            if (report is not null && report.Run != run && at <= report.RunAt)
            {
                return (null, false);
            }

            var started = report is null || report.Run != run;
            if (started)
            {
                report = new ServerLifecycleReport
                {
                    ApiPort = apiPort,
                    Run = run,
                    RunAt = at
                };
            }

            if (!record(report) && !started)
            {
                return (report, false);
            }

            await _reports.ReplaceOneAsync(x => x.ApiPort == apiPort, report, new ReplaceOptions { IsUpsert = true });
            return (report, true);
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool RecordGoal(ServerLifecycleReport report, string goal, long sequence)
    {
        if (goal.Length == 0 || sequence <= report.GoalSequence)
        {
            return false;
        }

        report.Goal = goal;
        report.GoalSequence = sequence;
        return true;
    }

    private static bool RecordPhase(ServerLifecycleReport report, string goal, string phase, long sequence, DateTime at)
    {
        if (phase.Length == 0 || report.Phases.Any(item => item.Sequence == sequence))
        {
            return false;
        }

        report.Phases.Add(
            new ServerLifecyclePhase
            {
                Sequence = sequence,
                Goal = goal,
                Phase = phase,
                At = at
            }
        );
        report.Phases.Sort((left, right) => left.Sequence.CompareTo(right.Sequence));
        return true;
    }

    private static bool RecordParticipant(ServerLifecycleReport report, IReadOnlyDictionary<string, object> data, long sequence)
    {
        var participant = new ServerLifecycleParticipant
        {
            Sequence = sequence,
            Name = Text(data, "name"),
            Phase = Text(data, "phase"),
            Result = Text(data, "result"),
            Detail = Text(data, "detail")
        };
        if (participant.Name.Length == 0 || participant.Phase.Length == 0 || participant.Result.Length == 0)
        {
            return false;
        }

        var previous = report.Participants.FirstOrDefault(item => item.Name == participant.Name && item.Phase == participant.Phase);
        if (previous is not null && sequence <= previous.Sequence)
        {
            return false;
        }

        report.Participants.Remove(previous);
        report.Participants.Add(participant);
        return true;
    }

    private static bool RecordProducer(ServerLifecycleReport report, IReadOnlyDictionary<string, object> data, long sequence)
    {
        var id = (int)Number(data.GetValueOrDefault("id"));
        if (id <= 0)
        {
            return false;
        }

        var producer = report.Producers.FirstOrDefault(item => item.Id == id);
        var changed = producer is null;
        if (producer is null)
        {
            producer = new ServerLifecycleProducer { Id = id };
            report.Producers.Add(producer);
            report.Producers.Sort((left, right) => left.Id.CompareTo(right.Id));
        }

        var role = Text(data, "role");
        if (role.Length > 0 && producer.Role.Length == 0)
        {
            producer.Role = role;
            changed = true;
        }

        var seal = Text(data, "seal");
        if (seal.Length > 0 && sequence > producer.SealSequence)
        {
            producer.Seal = seal;
            producer.SealSequence = sequence;
            changed = true;
        }

        if (data.ContainsKey("departed") && producer.DepartedSequence is null)
        {
            producer.DepartedSequence = sequence;
            changed = true;
        }

        var departed = report.Producers.Where(item => item.DepartedSequence is not null).OrderBy(item => item.DepartedSequence).ToList();
        foreach (var evicted in departed.Take(departed.Count - DepartedLimit))
        {
            report.Producers.Remove(evicted);
        }

        return changed;
    }

    private static string Text(IReadOnlyDictionary<string, object> data, string key) => data.GetValueOrDefault(key)?.ToString() ?? "";

    private static long Number(object value) =>
        value switch
        {
            int number                                           => number,
            long number                                          => number,
            double number                                        => (long)number,
            string text when long.TryParse(text, out var parsed) => parsed,
            _                                                    => 0
        };
}
