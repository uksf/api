using System.Collections.Concurrent;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryAgedLaunch
{
    private static readonly TimeSpan WarnAfter = TimeSpan.FromDays(30);
    private static readonly ConcurrentDictionary<string, DateOnly> LastWarned = new();

    public static void WarnIfAged(TelemetryService service, TelemetryLaunchRecord record, string source, Action<Exception> warn)
    {
        var now = service.Clock.GetUtcNow().UtcDateTime;
        var age = now - record.StartedAt.ToUniversalTime();
        if (age < WarnAfter) return;
        var today = DateOnly.FromDateTime(now);
        var key = source + "|" + record.ProcessId + "|" + record.StartTicks;
        if (LastWarned.TryGetValue(key, out var last) && last == today) return;
        LastWarned[key] = today;
        warn?.Invoke(
            new InvalidOperationException(
                "Telemetry launch " + record.LaunchId + " has not been copied after " + (int)age.TotalDays + " days; it stays at " + source
            )
        );
    }
}
