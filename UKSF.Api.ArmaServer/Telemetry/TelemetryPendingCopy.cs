using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using static UKSF.Api.ArmaServer.Telemetry.TelemetryLaunchFolder;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryPendingCopy
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task Run(
        TelemetryService service,
        Func<TrackedProcess, OwnedProcessState> probe,
        Action<Exception> warn,
        CancellationToken cancellationToken
    )
    {
        if (service is null) return;
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var today = DateOnly.FromDateTime(service.Clock.GetUtcNow().UtcDateTime);
            foreach (var record in service.Launches.All())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var found = new List<Exception>();
                try
                {
                    await CopyOne(service, record, probe, found.Add, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    found.Add(exception);
                }

                service.Diagnostics.Deliver(record?.ServerId + "/" + record?.Slot + "/" + record?.LaunchId, today, found, record?.Copied == true, warn);
            }
        }
        finally
        {
            Gate.Release();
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
        var current = service.ResolveSpool(record.Executable);
        if (string.IsNullOrEmpty(record.SpoolRoot) || !Same(record.SpoolRoot, current))
        {
            if (!string.IsNullOrEmpty(record.SpoolRoot))
            {
                var old = Path.GetFullPath(record.SpoolRoot);
                TelemetryAgedLaunch.DeleteIfExpired(service, record, old, Path.Combine(old, record.ServerId, record.Slot, record.LaunchId), warn);
            }

            return;
        }

        var spool = Path.GetFullPath(record.SpoolRoot);
        try
        {
            service.ValidateSpool(spool);
        }
        catch (InvalidOperationException exception)
        {
            warn?.Invoke(exception);
            return;
        }

        var source = Path.GetFullPath(Path.Combine(spool, record.ServerId, record.Slot, record.LaunchId));
        if (!TelemetryPaths.LexicalUnder(spool, source))
        {
            Refuse(warn, "Telemetry source escaped the spool");
            return;
        }

        if (Linked(spool, source))
        {
            Refuse(warn, "link " + source);
            return;
        }

        var access = AccessOf(source);
        if (access == FolderAccess.Missing)
        {
            Refuse(warn, "missing " + source);
            record.Copied = true;
            service.Launches.Save(record);
            return;
        }

        if (access == FolderAccess.Unreadable)
        {
            Refuse(warn, "unreadable " + source);
            TelemetryAgedLaunch.DeleteIfExpired(service, record, spool, source, warn);
            return;
        }

        if (!record.Ingested && !await Ingest(service, record, spool, source, warn, cancellationToken)) return;

        var refused = Remove(service, spool, source);
        if (refused is not null)
        {
            Refuse(warn, "copied but could not delete " + source + ": " + refused);
            return;
        }

        record.Copied = true;
        service.Launches.Save(record);
    }

    private static async Task<bool> Ingest(
        TelemetryService service,
        TelemetryLaunchRecord record,
        string spool,
        string source,
        Action<Exception> warn,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (!await IngestLaunch(service, spool, source, warn, cancellationToken))
            {
                TelemetryAgedLaunch.DeleteIfExpired(service, record, spool, source, warn);
                return false;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (exception is UnauthorizedAccessException or IOException) Refuse(warn, "unreadable " + source);
            else warn?.Invoke(exception);
            TelemetryAgedLaunch.DeleteIfExpired(service, record, spool, source, warn);
            return false;
        }

        record.Ingested = true;
        service.Launches.Save(record);
        return true;
    }

    private static async Task<bool> IngestLaunch(
        TelemetryService service,
        string spool,
        string launchFolder,
        Action<Exception> warn,
        CancellationToken cancellationToken
    )
    {
        var complete = true;
        foreach (var runDir in Children(launchFolder))
        {
            if (Reparse(runDir))
            {
                Refuse(warn, "link " + runDir);
                return false;
            }

            if (!RecognizedDirectory(runDir, warn))
            {
                complete = false;
                continue;
            }

            var runFull = Path.GetFullPath(runDir);
            if (!TelemetryPaths.LexicalUnder(spool, runFull) || Linked(spool, runFull))
            {
                Refuse(warn, "link " + runFull);
                return false;
            }

            foreach (var producerDir in Children(runFull))
            {
                if (Reparse(producerDir))
                {
                    Refuse(warn, "link " + producerDir);
                    return false;
                }

                if (!RecognizedDirectory(producerDir, warn))
                {
                    complete = false;
                    continue;
                }

                var producerFull = Path.GetFullPath(producerDir);
                if (!TelemetryPaths.LexicalUnder(spool, producerFull) || Linked(spool, producerFull))
                {
                    Refuse(warn, "link " + producerFull);
                    return false;
                }

                if (!await TelemetryCopy.IngestProducer(service, producerFull, cancellationToken, (file, outcome) => Refuse(warn, outcome + " " + file)))
                    complete = false;
            }
        }

        return complete;
    }

    private static bool RecognizedDirectory(string path, Action<Exception> warn)
    {
        if (Directory.Exists(path) && Component(Path.GetFileName(path))) return true;
        Refuse(warn, "unrecognized " + path);
        return false;
    }

    private static void Refuse(Action<Exception> warn, string reason) => warn?.Invoke(new InvalidOperationException(reason));
}
