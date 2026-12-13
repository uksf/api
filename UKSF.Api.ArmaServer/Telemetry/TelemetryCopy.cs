using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry;

public static class TelemetryCopy
{
    public static async Task Ingest(TelemetryService service, string folder, Action<Exception> warn = null, CancellationToken cancellationToken = default)
    {
        if (service is null || string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var path in Files(Path.GetFullPath(folder)))
        {
            try
            {
                if (path.EndsWith(".seg.gz", StringComparison.OrdinalIgnoreCase)) await IngestSealed(service, path, cancellationToken);
                else if (path.EndsWith(".open", StringComparison.OrdinalIgnoreCase)) await IngestOpen(service, path, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                warn?.Invoke(exception);
            }
        }
    }

    private static IEnumerable<string> Files(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(root, "*", options).Where(path => IsUnder(root, path));
    }

    private static bool IsUnder(string root, string path)
    {
        var full = Path.GetFullPath(path);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static async Task IngestSealed(TelemetryService service, string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (!TryIdentity(Ungzip(bytes), out var run, out var producer, out var segNo)) return;
        await Store(service, run, producer, segNo, bytes, cancellationToken);
    }

    private static async Task IngestOpen(TelemetryService service, string path, CancellationToken cancellationToken)
    {
        var complete = CompleteLines(await File.ReadAllBytesAsync(path, cancellationToken));
        if (complete.Length == 0 || !TryIdentity(complete, out var run, out var producer, out var segNo)) return;
        await Store(service, run, producer, segNo, complete, cancellationToken);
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

    private static async Task Store(TelemetryService service, string run, int producer, int segNo, byte[] bytes, CancellationToken cancellationToken)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var body = new MemoryStream(bytes, writable: false);
        await service.Store(run, producer, segNo, hash, body, cancellationToken);
    }
}
