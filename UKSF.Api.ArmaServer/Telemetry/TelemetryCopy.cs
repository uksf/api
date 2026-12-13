using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry;

public static class TelemetryCopy
{
    internal static async Task<bool> IngestProducer(
        TelemetryService service,
        string folder,
        CancellationToken cancellationToken,
        Action<string, string> report = null
    )
    {
        var files = Files(folder).ToList();
        var sealedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
            if (Sealed(path))
                sealedStems.Add(Stem(path));

        var complete = true;
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0 || (!Sealed(path) && !Open(path)))
                {
                    report?.Invoke(path, "unrecognized");
                    complete = false;
                }
                else if (Sealed(path))
                {
                    if (!await IngestSealed(service, path, cancellationToken, report)) complete = false;
                }
                else if (Open(path) && !sealedStems.Contains(Stem(path)))
                {
                    if (!await IngestOpen(service, path, cancellationToken, report)) complete = false;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                report?.Invoke(path, "read-error");
                complete = false;
            }
        }

        return complete;
    }

    private static IEnumerable<string> Files(string folder)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        foreach (var path in Directory.EnumerateFileSystemEntries(folder, "*", options))
        {
            if (!TelemetryPaths.LexicalUnder(folder, path)) continue;
            if (Link(path)) throw new IOException("link " + path);
            yield return path;
        }
    }

    private static bool Link(string path) => File.ResolveLinkTarget(path, false) is not null || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool Sealed(string path) => path.EndsWith(".seg.gz", StringComparison.OrdinalIgnoreCase);
    private static bool Open(string path) => path.EndsWith(".open", StringComparison.OrdinalIgnoreCase);

    private static string Stem(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".seg.gz", StringComparison.OrdinalIgnoreCase)) return name[..^7];
        if (name.EndsWith(".open", StringComparison.OrdinalIgnoreCase)) return name[..^5];
        return name;
    }

    private static async Task<bool> IngestSealed(TelemetryService service, string path, CancellationToken cancellationToken, Action<string, string> report)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (!TryIdentity(Ungzip(bytes), out var run, out var producer, out var segNo)) return false;
        return await Store(service, path, run, producer, segNo, bytes, cancellationToken, report);
    }

    private static async Task<bool> IngestOpen(TelemetryService service, string path, CancellationToken cancellationToken, Action<string, string> report)
    {
        var complete = CompleteLines(await File.ReadAllBytesAsync(path, cancellationToken));
        if (complete.Length == 0 || !TryIdentity(complete, out var run, out var producer, out var segNo)) return false;
        return await Store(service, path, run, producer, segNo, complete, cancellationToken, report);
    }

    public static byte[] CompleteLines(byte[] bytes)
    {
        if (bytes is not { Length: > 0 }) return [];
        var end = Array.LastIndexOf(bytes, (byte)'\n');
        if (end < 0) return [];
        var complete = new byte[end + 1];
        Buffer.BlockCopy(bytes, 0, complete, 0, complete.Length);
        return complete;
    }

    private static byte[] Ungzip(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    internal static bool TryIdentity(byte[] text, out string run, out int producer, out int segNo)
    {
        run = null;
        producer = 0;
        segNo = 0;
        if (text is not { Length: > 0 }) return false;
        var header = Encoding.UTF8.GetString(text);
        var lineEnd = header.IndexOf('\n');
        if (lineEnd < 0) return false;
        var fields = header[..lineEnd].TrimEnd('\r').Split('\t');
        if (fields.Length < 5 || fields[0] != "H" || !TelemetryService.ValidIdentity(fields[1])) return false;
        if (!int.TryParse(fields[2], out producer) || !int.TryParse(fields[4], out segNo)) return false;
        run = fields[1];
        return true;
    }

    private static async Task<bool> Store(
        TelemetryService service,
        string path,
        string run,
        int producer,
        int segNo,
        byte[] bytes,
        CancellationToken cancellationToken,
        Action<string, string> report
    )
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var body = new MemoryStream(bytes, writable: false);
        var result = await service.Store(run, producer, segNo, hash, body, cancellationToken);
        if (result.Status is "retry" or "conflict")
        {
            report?.Invoke(path, result.Status);
            return false;
        }

        return result.Status is "committed" or "duplicate";
    }
}
