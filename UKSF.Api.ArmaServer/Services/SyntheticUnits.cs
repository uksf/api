using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

public sealed class SyntheticUnits(LaunchUnits units, string environment)
{
    private const string Prefix = "synthetic-";
    private readonly string _own = Prefix + InstanceName(environment) + "-";

    public string Main => LaunchUnits.Named(_own + "main");

    public bool Available => units.Available;

    public bool MainActive => units.IsActive(Main);

    public LaunchUnitState MainState => Query(Main);

    public LaunchUnitState Query(string unit) => units.Query(unit);

    public string HeadlessClient(int index) => LaunchUnits.Named(_own + "hc" + index);

    public IReadOnlyList<string> LiveOnHost() => Live(Prefix + "*");

    public IReadOnlyList<string> LiveOwn() => Live(_own + "*");

    public IReadOnlyList<string> LivePeers() => LiveOnHost()?.Where(unit => !LaunchUnits.InstanceOf(unit).StartsWith(_own, StringComparison.Ordinal)).ToList();

    public async Task StopOwnAsync(int pollMs, IUksfLogger logger, string owner, CancellationToken cancellationToken = default)
    {
        var warned = false;
        while (true)
        {
            var live = LiveOwn();
            if (live is { Count: 0 }) return;

            foreach (var unit in live ?? [])
            {
                try
                {
                    units.Stop(unit);
                }
                catch (Exception exception)
                {
                    if (!warned) logger.LogError(exception);
                }
            }

            if (!warned)
            {
                logger.LogWarning(
                    $"{owner} units {(live is null ? "could not be read" : string.Join(", ", live))}; the launch slot stays held until they are proven stopped"
                );
                warned = true;
            }

            await Task.Delay(pollMs, cancellationToken);
        }
    }

    private IReadOnlyList<string> Live(string pattern)
    {
        IReadOnlyList<string> names;
        try
        {
            names = units.List(pattern);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or IOException)
        {
            return null;
        }

        var live = new List<string>();
        foreach (var name in names)
        {
            switch (units.Query(name))
            {
                case LaunchUnitState.Unknown: return null;
                case LaunchUnitState.Running: live.Add(name); break;
            }
        }

        return live;
    }

    private static string InstanceName(string environment)
    {
        var name = new string((environment ?? "").ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return name.Length > 0 ? name : "local";
    }
}
