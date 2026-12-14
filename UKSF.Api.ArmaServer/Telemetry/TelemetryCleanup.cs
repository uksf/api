namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryCleanup
{
    internal static readonly TimeSpan KeepFor = TimeSpan.FromDays(3);

    public static bool RemoveIfExpired(TelemetryService service, TelemetryPending pending, TelemetryLaunchRecord record, string spool, Action<string> report)
    {
        if (record.ExitSeenAt is not { } exitSeenAt || service.Clock.GetUtcNow().UtcDateTime - exitSeenAt < KeepFor) return false;
        var folder = Path.GetFullPath(record.Folder);
        var refused = Remove(service, pending, spool, folder);
        if (refused is not null)
        {
            report("Telemetry launch " + record.LaunchId + " could not be deleted at " + folder + ": " + refused);
            return false;
        }

        service.Launches.Remove(record);
        report("Telemetry launch " + record.LaunchId + " was not copied within " + KeepFor.Days + " days of exit and was deleted from " + folder);
        return true;
    }

    public static string Remove(TelemetryService service, TelemetryPending pending, string spool, string folder)
    {
        if (pending.Error is not null) return "launch state incomplete at " + pending.Error;
        try
        {
            var root = Path.GetFullPath(spool);
            var target = Path.GetFullPath(folder);
            if (!TelemetryPaths.LexicalUnder(root, target)) return "outside the spool";
            if (TelemetryPaths.Linked(root, target)) return "behind a link";
            lock (service.RootLock)
            {
                if (TelemetryPaths.Overlap(service.Archive, target)) return "overlapping the archive";
                if (TelemetryPaths.Overlap(service.Launches.Root, target)) return "overlapping the launch state";
                if (service.AdmittedSpools().Concat(pending.Roots).Any(other => TelemetryPaths.Within(target, other))) return "holding another spool";
                switch (TelemetryPaths.Present(target))
                {
                    case false: return null;
                    case null:  return "unreadable";
                }

                Directory.Delete(target, true);
                return null;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return exception.Message;
        }
    }
}

internal sealed class TelemetryDailyGate
{
    private readonly Dictionary<string, DateOnly> _delivered = [];

    public void Deliver(string key, DateOnly today, IReadOnlyList<string> found, bool finished, Action<string> warn)
    {
        var prefix = key + "\n";
        lock (_delivered)
        {
            foreach (var stale in _delivered.Where(x => x.Value != today || (finished && x.Key.StartsWith(prefix, StringComparison.Ordinal)))
                                            .Select(x => x.Key)
                                            .ToList()) _delivered.Remove(stale);
            foreach (var message in found)
                if (finished || _delivered.TryAdd(prefix + message, today))
                    warn(message);
        }
    }
}
