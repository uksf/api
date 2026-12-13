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
            service.NoteSpool(spool);
            RefuseLink(quarantine);
            RefuseOverlap(service, quarantine);
            Directory.CreateDirectory(quarantine);
            RefuseLink(quarantine);
            RefuseOverlap(service, quarantine);
            var destination = Path.Combine(quarantine, record.ServerId + "-" + record.Slot + "-" + record.LaunchId + "-" + Guid.NewGuid().ToString("N"));
            RefuseOverlap(service, destination);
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

    private static void RefuseLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Quarantine is a link: " + path);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static void RefuseOverlap(TelemetryService service, string path)
    {
        if (service.OverlapsProtected(path)) throw new IOException("Quarantine overlaps a protected root: " + path);
    }
}
