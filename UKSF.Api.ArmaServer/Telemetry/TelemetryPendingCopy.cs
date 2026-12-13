using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryPendingCopy
{
    public static async Task Run(
        TelemetryService service,
        Func<TrackedProcess, OwnedProcessState> probe,
        Action<Exception> warn,
        CancellationToken cancellationToken
    )
    {
        if (service?.SpoolRoot is not { Length: > 0 } spool) return;
        foreach (var record in service.Launches.All())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await CopyOne(service, spool, record, probe, warn, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                warn?.Invoke(exception);
            }
        }
    }

    internal static bool Component(string value)
    {
        if (value is not { Length: > 0 and <= 128 } || value is "." or "..") return false;
        if (Path.IsPathRooted(value) || value.Contains(':')) return false;
        if (value.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0) return false;
        return value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    private static async Task CopyOne(
        TelemetryService service,
        string spool,
        TelemetryLaunchRecord record,
        Func<TrackedProcess, OwnedProcessState> probe,
        Action<Exception> warn,
        CancellationToken cancellationToken
    )
    {
        if (record is null || record.Copied) return;
        if (!Component(record.ServerId) || !Component(record.Slot) || !Component(record.LaunchId))
        {
            Refuse(warn, "Invalid telemetry path component");
            return;
        }

        if (record.ProcessId <= 0 || record.StartedAt == default) return;
        if (probe(record.Identity) != OwnedProcessState.Gone) return;
        if (service.ArchiveInside(spool))
        {
            Refuse(warn, "Telemetry archive is inside the spool");
            return;
        }

        var source = Path.GetFullPath(Path.Combine(spool, "v3", record.ServerId, record.Slot, record.LaunchId));
        if (!TelemetryPaths.LexicalUnder(spool, source))
        {
            Refuse(warn, "Telemetry source escaped the spool");
            return;
        }

        if (!await IngestLaunch(service, spool, source, warn, cancellationToken)) return;
        record.Copied = true;
        service.Launches.Save(record);
    }

    private static void Refuse(Action<Exception> warn, string reason) => warn?.Invoke(new InvalidOperationException(reason));

    private static async Task<bool> IngestLaunch(
        TelemetryService service,
        string spool,
        string launchFolder,
        Action<Exception> warn,
        CancellationToken cancellationToken
    )
    {
        if (!Directory.Exists(launchFolder)) return true;
        var complete = true;
        foreach (var runDir in Directories(launchFolder))
        {
            if (!Component(Path.GetFileName(runDir))) continue;
            var runFull = Path.GetFullPath(runDir);
            if (!TelemetryPaths.LexicalUnder(spool, runFull))
            {
                Refuse(warn, "Telemetry source escaped the spool");
                return false;
            }

            foreach (var producerDir in Directories(runFull))
            {
                if (!Component(Path.GetFileName(producerDir))) continue;
                var producerFull = Path.GetFullPath(producerDir);
                if (!TelemetryPaths.LexicalUnder(spool, producerFull))
                {
                    Refuse(warn, "Telemetry source escaped the spool");
                    return false;
                }

                if (!await TelemetryCopy.IngestProducer(service, producerFull, cancellationToken)) complete = false;
            }
        }

        return complete;
    }

    private static IEnumerable<string> Directories(string folder)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateDirectories(folder, "*", options).Where(path => TelemetryPaths.LexicalUnder(folder, path));
    }
}
