using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;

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
            foreach (var record in service.Launches.All())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await CopyOne(service, record, probe, warn, cancellationToken);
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
        if (string.IsNullOrEmpty(record.SpoolRoot) || !Same(record.SpoolRoot, current)) return;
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

        var source = Path.GetFullPath(Path.Combine(spool, "v3", record.ServerId, record.Slot, record.LaunchId));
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
            TelemetryQuarantine.MoveIfAged(service, record, spool, source, warn);
            return;
        }

        try
        {
            if (!await IngestLaunch(service, spool, source, warn, cancellationToken))
            {
                TelemetryQuarantine.MoveIfAged(service, record, spool, source, warn);
                return;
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
            TelemetryQuarantine.MoveIfAged(service, record, spool, source, warn);
            return;
        }

        record.Copied = true;
        service.Launches.Save(record);
        DeleteFolder(source);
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

    private static EnumerationOptions Seen() => new() { IgnoreInaccessible = false, AttributesToSkip = 0 };

    private static IEnumerable<string> Children(string folder) => Directory.EnumerateFileSystemEntries(folder, "*", Seen());

    private static bool RecognizedDirectory(string path, Action<Exception> warn)
    {
        if (Directory.Exists(path) && Component(Path.GetFileName(path))) return true;
        Refuse(warn, "unrecognized " + path);
        return false;
    }

    private static bool Linked(string spool, string folder)
    {
        var current = Path.GetFullPath(folder);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(spool));
        while (true)
        {
            if (Same(current, root)) return false;
            if (Reparse(current)) return true;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || Same(parent, current)) return false;
            current = parent;
        }
    }

    private static bool Reparse(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return true;
            return File.ResolveLinkTarget(path, false) is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static FolderAccess AccessOf(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            _ = Directory.EnumerateFileSystemEntries(path).FirstOrDefault();
            return FolderAccess.Present;
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            return FolderAccess.Missing;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return FolderAccess.Unreadable;
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private static bool Same(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private static void Refuse(Action<Exception> warn, string reason) => warn?.Invoke(new InvalidOperationException(reason));

    private enum FolderAccess
    {
        Present,
        Missing,
        Unreadable
    }
}
