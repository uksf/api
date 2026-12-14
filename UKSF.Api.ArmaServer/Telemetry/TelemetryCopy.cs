using System.Security.Cryptography;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryCopy
{
    private static readonly StringComparison NameComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static async Task<bool> IngestLaunch(
        TelemetryService service,
        string spool,
        string launchFolder,
        Action<string> report,
        CancellationToken cancellationToken
    )
    {
        var complete = true;
        foreach (var runDir in TelemetryPaths.Children(launchFolder))
        {
            var run = Admitted(spool, runDir, report);
            if (run is null) return false;
            if (!run.Value)
            {
                complete = false;
                continue;
            }

            foreach (var producerDir in TelemetryPaths.Children(runDir))
            {
                var producer = Admitted(spool, producerDir, report);
                if (producer is null) return false;
                if (!producer.Value || !await IngestProducer(service, producerDir, report, cancellationToken)) complete = false;
            }
        }

        return complete;
    }

    private static bool? Admitted(string spool, string directory, Action<string> report)
    {
        if (TelemetryPaths.Reparse(directory) || !TelemetryPaths.LexicalUnder(spool, directory) || TelemetryPaths.Linked(spool, directory))
        {
            report("link " + directory);
            return null;
        }

        if (Directory.Exists(directory) && TelemetryLaunchStore.Component(Path.GetFileName(directory))) return true;
        report("unrecognized " + directory);
        return false;
    }

    private static async Task<bool> IngestProducer(TelemetryService service, string folder, Action<string> report, CancellationToken cancellationToken)
    {
        var files = Files(folder).ToList();
        var sealedStems = new HashSet<string>(
            files.Where(Sealed).Select(Stem),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        );
        var complete = true;
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0 || (!Sealed(path) && !Open(path)))
                {
                    report("unrecognized " + path);
                    complete = false;
                }
                else if (Sealed(path) || !sealedStems.Contains(Stem(path)))
                {
                    if (!await Ingest(service, path, report, cancellationToken)) complete = false;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                report("read-error " + path);
                complete = false;
            }
        }

        return complete;
    }

    private static IEnumerable<string> Files(string folder)
    {
        foreach (var path in TelemetryPaths.Children(folder))
        {
            if (!TelemetryPaths.LexicalUnder(folder, path)) continue;
            if (TelemetryPaths.Reparse(path)) throw new IOException("link " + path);
            yield return path;
        }
    }

    private static bool Sealed(string path) => path.EndsWith(".seg.gz", NameComparison);
    private static bool Open(string path) => path.EndsWith(".open", NameComparison);
    private static string Stem(string path) => Path.GetFileName(path)[..^(Sealed(path) ? 7 : 5)];

    private static async Task<bool> Ingest(TelemetryService service, string path, Action<string> report, CancellationToken cancellationToken)
    {
        byte[] bytes;
        SegmentIdentity? identity;
        if (Sealed(path))
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            identity = TelemetrySegment.Header(path);
        }
        else
        {
            var complete = TelemetrySegment.CompleteLines(await File.ReadAllBytesAsync(path, cancellationToken));
            identity = TelemetrySegment.Identity(complete);
            bytes = identity is null ? [] : TelemetrySegment.Seal(complete);
        }

        if (identity is not { } segment)
        {
            report("unreadable header " + path);
            return false;
        }

        if (!PlacedAt(path, segment))
        {
            report($"identity {segment.Run}/{segment.Producer}/{segment.SegNo} does not match its place " + path);
            return false;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var body = new MemoryStream(bytes, false);
        var result = await service.Store(segment.Run, segment.Producer, segment.SegNo, hash, body, cancellationToken);
        if (result.Status is "committed" or "duplicate") return true;
        report(result.Status + " " + path);
        return false;
    }

    private static bool PlacedAt(string path, SegmentIdentity segment)
    {
        var producerDir = Path.GetDirectoryName(path);
        var runDir = Path.GetDirectoryName(producerDir);
        return int.TryParse(Stem(path), out var segNo) &&
               segNo == segment.SegNo &&
               Path.GetFileName(producerDir) == segment.Producer.ToString() &&
               Path.GetFileName(runDir) == segment.Run;
    }
}
