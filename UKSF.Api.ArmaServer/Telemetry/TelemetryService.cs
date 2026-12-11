using System.Security.Cryptography;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryService
{
    private const int TokenLifetimeDays = 31;
    private static readonly SemaphoreSlim CommitLock = new(1, 1);
    private readonly ITelemetryIndex _index;
    private readonly string _root;
    public TelemetryLaunchStore Launches { get; }

    public TelemetryService(ITelemetryIndex index, IConfiguration configuration)
    {
        _index = index;
        _root = Path.GetFullPath(configuration["Telemetry:StorageRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry"));
        Launches = new TelemetryLaunchStore(configuration["Telemetry:StateRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry-state"));
        var spool = configuration["Telemetry:SpoolRoot"];
        if (!string.IsNullOrWhiteSpace(spool)) ValidateSpool(spool);
        foreach (var launch in Launches.All()) ValidateSpool(Path.Combine(launch.ExeDirectory, "uksf_telemetry"));
    }

    public void ValidateSpool(string spool)
    {
        if (Overlap(_root, spool)) throw new InvalidOperationException("Telemetry archive overlaps the spool root");
    }

    private static bool Overlap(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        return a.Equals(b, comparison) ||
               a.StartsWith(b + Path.DirectorySeparatorChar, comparison) ||
               b.StartsWith(a + Path.DirectorySeparatorChar, comparison);
    }

    public async Task<string> IssueToken(string runId, int producerId)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await _index.SaveToken(
            new TelemetryToken
            {
                Hash = HashToken(token),
                RunId = runId,
                ProducerId = producerId,
                ExpiresAt = DateTime.UtcNow.AddDays(TokenLifetimeDays)
            }
        );
        return token;
    }

    public Task<bool> ValidToken(string token, string runId, int producerId) => _index.ValidToken(HashToken(token), runId, producerId, DateTime.UtcNow);
    private static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool ValidIdentity(string runId) =>
        runId is { Length: > 0 and <= 128 } && runId is not ("." or "..") && runId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public async Task<(string Status, TelemetryReceipt Receipt)> Store(
        string runId,
        int producerId,
        int segNo,
        string expectedHash,
        Stream body,
        CancellationToken cancellationToken
    )
    {
        if (expectedHash is not { Length: 64 } || expectedHash.Any(c => !char.IsAsciiHexDigitLower(c))) return ("badHash", null);
        Directory.CreateDirectory(_root);
        var tempPath = Path.Combine(_root, $".{Guid.NewGuid():N}.tmp");
        try
        {
            long bytes = 0;
            string hash;
            await using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int count;
                while ((count = await body.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    bytes += count;
                    hasher.AppendData(buffer, 0, count);
                    await temp.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                }

                hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (hash != expectedHash) return ("badHash", null);
                temp.Flush(true);
            }

            await CommitLock.WaitAsync(cancellationToken);
            try
            {
                var existing = await _index.Get(runId, producerId, segNo);
                if (existing is not null && existing.Sha256 != hash) return ("conflict", null);
                var filePath = Path.Combine(_root, hash);
                if (File.Exists(filePath))
                {
                    string storedHash;
                    await using (var stored = File.OpenRead(filePath))
                        storedHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, cancellationToken));
                    if (storedHash != hash) File.Delete(filePath);
                }

                if (!File.Exists(filePath)) File.Move(tempPath, filePath, false);
                TelemetryDiskSync.SyncDirectories(_root);
                if (existing is not null) return ("duplicate", Receipt(existing, "duplicate"));
                var entry = await _index.Insert(
                    new TelemetryEntry
                    {
                        RunId = runId,
                        ProducerId = producerId,
                        SegNo = segNo,
                        Sha256 = hash,
                        Bytes = bytes,
                        ReceivedAt = DateTime.UtcNow
                    }
                );
                if (entry.Sha256 != hash) return ("conflict", null);
                return ("committed", Receipt(entry, "committed"));
            }
            finally
            {
                CommitLock.Release();
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static TelemetryReceipt Receipt(TelemetryEntry entry, string status) => new(entry.RunId, entry.ProducerId, entry.SegNo, entry.Sha256, status);
}
