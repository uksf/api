namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryLaunchAgedException(string message) : Exception(message);

internal static class TelemetryAgedLaunch
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(3);

    public static void DeleteIfExpired(TelemetryService service, TelemetryLaunchRecord record, string spool, string source, Action<Exception> warn)
    {
        var age = service.Clock.GetUtcNow().UtcDateTime - record.StartedAt.ToUniversalTime();
        if (age < KeepFor) return;
        var folder = Path.GetFullPath(source);
        var refused = TelemetryLaunchFolder.Remove(service, spool, folder);
        if (refused is not null)
        {
            warn?.Invoke(new TelemetryLaunchAgedException("Telemetry launch " + record.LaunchId + " could not be deleted at " + folder + ": " + refused));
            return;
        }

        record.Copied = true;
        service.Launches.Save(record);
        warn?.Invoke(
            new TelemetryLaunchAgedException(
                "Telemetry launch " + record.LaunchId + " was not copied within " + KeepFor.Days + " days and was deleted from " + folder
            )
        );
    }
}

internal sealed class TelemetryDailyGate
{
    private readonly Dictionary<string, DateOnly> _delivered = [];

    public bool Deliver(string key, DateOnly today, IReadOnlyList<Exception> found, bool finished, Action<Exception> warn)
    {
        if (warn is null) return false;
        var prefix = key + "\n";
        var delivered = false;
        lock (_delivered)
        {
            foreach (var stale in _delivered.Where(x => x.Value != today || (finished && x.Key.StartsWith(prefix, StringComparison.Ordinal)))
                                            .Select(x => x.Key)
                                            .ToList()) _delivered.Remove(stale);
            foreach (var exception in found)
            {
                var entry = prefix + exception.GetType().Name + ":" + exception.Message;
                if (!finished && !_delivered.TryAdd(entry, today)) continue;
                warn(exception);
                delivered = true;
            }
        }

        return delivered;
    }
}
