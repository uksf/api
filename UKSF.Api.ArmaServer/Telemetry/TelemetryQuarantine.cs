namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryQuarantine
{
    public static void MoveIfAged(TelemetryService service, TelemetryLaunchRecord record, string spool, string source, Action<Exception> warn)
    {
        if (service.Clock.GetUtcNow().UtcDateTime - record.StartedAt.ToUniversalTime() < TimeSpan.FromDays(30)) return;
        try
        {
            var resolved = TelemetryPaths.Resolve(spool);
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(resolved));
            if (parent is null) throw new IOException("Spool root has no parent");
            var quarantine = Path.Combine(parent, "telemetry-quarantine");
            if (TelemetryPaths.Overlap(quarantine, spool)) throw new IOException("Quarantine overlaps the spool root: " + quarantine);
            Directory.CreateDirectory(quarantine);
            if (TelemetryPaths.Overlap(quarantine, spool)) throw new IOException("Quarantine overlaps the spool root: " + quarantine);
            var destination = Path.Combine(quarantine, record.ServerId + "-" + record.Slot + "-" + record.LaunchId + "-" + Guid.NewGuid().ToString("N"));
            Directory.Move(source, destination);
            record.Copied = true;
            service.Launches.Save(record);
            warn?.Invoke(new InvalidOperationException("Quarantined telemetry launch " + record.LaunchId + " at " + destination));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke(new IOException("Failed to quarantine telemetry launch " + record.LaunchId, exception));
        }
    }
}
