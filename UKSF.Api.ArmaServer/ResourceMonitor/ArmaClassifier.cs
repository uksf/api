using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public record ManagedServer(string Id, string Name, TrackedProcess Server, IReadOnlyList<TrackedProcess> HeadlessClients, int? Players, string State);

public record ArmaInstance(
    RawProcess Process,
    string Series,
    string Label,
    string RunKey,
    string RunName,
    bool Managed,
    string Role,
    int? Players,
    string State
);

public class ArmaClassifier
{
    public const string OpRunKey = "op";
    public const string UnnamedRunKey = "unnamed";

    private Dictionary<string, string> _seriesByProcess = [];

    public static bool IsArma(RawProcess process) =>
        process.Argv.Count > 0 && Path.GetFileName(process.Argv[0].Replace('\\', '/')).StartsWith("arma3server", StringComparison.Ordinal);

    public List<ArmaInstance> Classify(IEnumerable<RawProcess> processes, IReadOnlyList<ManagedServer> managed)
    {
        List<ArmaInstance> instances = [];
        Dictionary<string, string> seriesByProcess = [];
        List<RawProcess> untracked = [];
        foreach (var process in processes.Where(IsArma).OrderBy(process => process.Started).ThenBy(process => process.Pid))
        {
            if (MatchManaged(process, managed) is { } instance)
            {
                instances.Add(instance);
            }
            else
            {
                untracked.Add(process);
            }
        }

        var live = untracked.Select(process => _seriesByProcess.GetValueOrDefault(process.Key)).Where(series => series is not null).ToHashSet();
        foreach (var process in untracked)
        {
            var (runKey, name) = UntrackedIdentity(process);
            if (!_seriesByProcess.TryGetValue(process.Key, out var series))
            {
                series = FreeSeries($"{runKey}:{name}", live);
                live.Add(series);
            }

            seriesByProcess[process.Key] = series;
            var suffix = series[$"{runKey}:{name}".Length..];
            var role = process.Argv.Any(argument => argument.Equals("-client", StringComparison.OrdinalIgnoreCase))
                ? ArmaRoles.HeadlessClient
                : ArmaRoles.Server;
            instances.Add(new ArmaInstance(process, series, name + suffix, runKey, RunName(runKey), false, role, null, "running"));
        }

        _seriesByProcess = seriesByProcess;
        return instances;
    }

    public static string RunName(string runKey)
    {
        if (runKey is OpRunKey or UnnamedRunKey)
        {
            return runKey;
        }

        var parts = runKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0                                                                         => runKey,
            > 1 when parts[^1].Equals("profiles", StringComparison.OrdinalIgnoreCase) => parts[^2],
            _                                                                         => parts[^1]
        };
    }

    private static ArmaInstance MatchManaged(RawProcess process, IReadOnlyList<ManagedServer> managed)
    {
        foreach (var server in managed)
        {
            if (Same(server.Server, process))
            {
                return new ArmaInstance(process, $"gs:{server.Id}", server.Name, OpRunKey, OpRunKey, true, ArmaRoles.Server, server.Players, server.State);
            }

            for (var index = 0; index < server.HeadlessClients.Count; index++)
            {
                if (Same(server.HeadlessClients[index], process))
                {
                    return new ArmaInstance(
                        process,
                        $"gs:{server.Id}:hc{index + 1}",
                        Argument(process, "-name=") is { Length: > 0 } name ? name : $"{server.Name} HC {index + 1}",
                        OpRunKey,
                        OpRunKey,
                        true,
                        ArmaRoles.HeadlessClient,
                        null,
                        server.State
                    );
                }
            }
        }

        return null;
    }

    private static bool Same(TrackedProcess tracked, RawProcess process)
    {
        if (tracked is null || tracked.ProcessId != process.Pid)
        {
            return false;
        }

        if (tracked.BootId is { Length: > 0 } trackedBoot &&
            tracked.StartTicks is { } trackedTicks &&
            process.BootId is { Length: > 0 } processBoot &&
            process.StartTicks is { } processTicks)
        {
            return trackedBoot == processBoot && trackedTicks == processTicks;
        }

        return (tracked.StartedAt - process.Started).Duration() < TimeSpan.FromMilliseconds(20);
    }

    private static (string RunKey, string Name) UntrackedIdentity(RawProcess process)
    {
        var profiles = Argument(process, "-profiles=")?.Replace('\\', '/').TrimEnd('/');
        var name = Argument(process, "-name=");
        if (string.IsNullOrEmpty(profiles))
        {
            return (UnnamedRunKey, process.Pid.ToString());
        }

        var slash = profiles.LastIndexOf('/');
        var parent = slash > 0 ? profiles[..slash] : "/";
        return (parent, string.IsNullOrEmpty(name) ? profiles[(slash + 1)..] : name);
    }

    private static string Argument(RawProcess process, string prefix) =>
        process.Argv.LastOrDefault(argument => argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..].Trim('"');

    private static string FreeSeries(string baseSeries, HashSet<string> live)
    {
        if (!live.Contains(baseSeries))
        {
            return baseSeries;
        }

        var number = 2;
        while (live.Contains($"{baseSeries} #{number}"))
        {
            number++;
        }

        return $"{baseSeries} #{number}";
    }
}
