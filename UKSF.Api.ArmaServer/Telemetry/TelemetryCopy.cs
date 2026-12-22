using System.Security.Cryptography;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryCopy
{
    private const int CheckpointBatch = 64;

    public static async Task<bool> IngestLaunch(
        TelemetryService service,
        TelemetryLaunchRecord record,
        string spool,
        string launchFolder,
        Action<string> report,
        CancellationToken cancellationToken
    )
    {
        var complete = true;
        foreach (var runDir in TelemetryPaths.Children(launchFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var run = Admitted(spool, runDir, report);
            if (run is null) return false;
            if (!run.Value)
            {
                complete = false;
                continue;
            }

            foreach (var producerDir in TelemetryPaths.Children(runDir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var producer = Admitted(spool, producerDir, report);
                if (producer is null) return false;
                if (!producer.Value || !await IngestProducer(service, record, launchFolder, producerDir, report, cancellationToken)) complete = false;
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

    private static async Task<bool> IngestProducer(
        TelemetryService service,
        TelemetryLaunchRecord record,
        string launchFolder,
        string folder,
        Action<string> report,
        CancellationToken cancellationToken
    )
    {
        var files = Files(folder, cancellationToken).ToList();
        var sealedByStem = files.Where(Sealed).ToDictionary(Stem, StringComparer.Ordinal);
        var complete = true;
        var uncheckpointed = 0;
        try
        {
            foreach (var path in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var progressKey = Path.GetRelativePath(launchFolder, path);
                if (record.Committed.Contains(progressKey)) continue;
                try
                {
                    if ((File.GetAttributes(path) & FileAttributes.Directory) != 0 || (!Sealed(path) && !Open(path)))
                    {
                        report("unrecognized " + path);
                        complete = false;
                    }
                    else if (!Sealed(path) && sealedByStem.TryGetValue(Stem(path), out var sealedPath))
                    {
                        if (!await Redundant(path, sealedPath, cancellationToken))
                        {
                            report($"open {path} holds rows its sealed segment {sealedPath} does not");
                            complete = false;
                        }
                    }
                    else if (await Ingest(service, path, report, cancellationToken))
                    {
                        record.Committed.Add(progressKey);
                        if (++uncheckpointed == CheckpointBatch)
                        {
                            service.Launches.Save(record);
                            uncheckpointed = 0;
                        }
                    }
                    else
                    {
                        complete = false;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    report("read-error " + path);
                    complete = false;
                }
            }
        }
        finally
        {
            if (uncheckpointed > 0) service.Launches.Save(record);
        }

        return complete;
    }

    private static IEnumerable<string> Files(string folder, CancellationToken cancellationToken)
    {
        foreach (var path in TelemetryPaths.Children(folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TelemetryPaths.LexicalUnder(folder, path)) continue;
            if (TelemetryPaths.Reparse(path)) throw new IOException("link " + path);
            yield return path;
        }
    }

    private static bool Sealed(string path) => path.EndsWith(".seg.gz", StringComparison.Ordinal);
    private static bool Open(string path) => path.EndsWith(".open", StringComparison.Ordinal);

    private static async Task<bool> Redundant(string openPath, string sealedPath, CancellationToken cancellationToken) =>
        await ReadBounded(openPath, cancellationToken) is { } open &&
        TelemetrySegment.Validate(sealedPath, cancellationToken, TelemetrySegment.CompleteLines(open)) is not null;

    internal static Func<string, CancellationToken, Task<byte[]>> ReadFile = File.ReadAllBytesAsync;

    private static async Task<byte[]> ReadBounded(string path, CancellationToken cancellationToken) =>
        new FileInfo(path).Length > TelemetrySegment.DecodedLimit ? null : await ReadFile(path, cancellationToken);

    private static string Stem(string path) => Path.GetFileName(path)[..^(Sealed(path) ? 7 : 5)];

    private static async Task<bool> Ingest(TelemetryService service, string path, Action<string> report, CancellationToken cancellationToken)
    {
        var bytes = await ReadBounded(path, cancellationToken);
        if (bytes is null)
        {
            report("oversized " + path);
            return false;
        }

        SegmentIdentity? identity;
        if (Sealed(path))
        {
            identity = TelemetrySegment.Validate(bytes, cancellationToken);
        }
        else
        {
            var complete = TelemetrySegment.CompleteLines(bytes);
            identity = TelemetrySegment.Identity(complete);
            bytes = identity is null ? [] : TelemetrySegment.Seal(complete);
        }

        if (identity is not { } segment)
        {
            report("incomplete, unreadable or oversized segment " + path);
            return false;
        }

        if (!PlacedAt(path, segment))
        {
            report($"identity {segment.Run}/{segment.Producer}/{segment.SegNo} does not match its place " + path);
            return false;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var result = await service.StoreValidated(segment, hash, bytes, cancellationToken);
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
