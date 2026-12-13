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
        try
        {
            service.ValidateSpool(spool);
            if (!TelemetryPaths.LexicalUnder(spool, folder) || TelemetryLaunchFolder.Linked(spool, folder))
                throw new IOException("Refusing to delete outside the spool or through a link: " + folder);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            warn?.Invoke(
                new TelemetryLaunchAgedException("Telemetry launch " + record.LaunchId + " could not be deleted at " + folder + ": " + exception.Message)
            );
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
        if (found.Count == 0 || warn is null) return false;
        lock (_delivered)
        {
            foreach (var stale in _delivered.Where(x => x.Value != today).Select(x => x.Key).ToList()) _delivered.Remove(stale);
            if (_delivered.ContainsKey(key) && !finished) return false;
            foreach (var exception in found) warn(exception);
            _delivered[key] = today;
            return true;
        }
    }
}
