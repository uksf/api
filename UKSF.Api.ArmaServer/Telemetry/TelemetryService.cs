using System.Security.Cryptography;
using System.Text;
using UKSF.Api.ArmaServer.Services;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryService
{
    private const int TokenLifetimeDays = 31;
    private static readonly SemaphoreSlim CommitLock = new(1, 1);
    private readonly ITelemetryIndex _index;
    private readonly string _root;
    public TelemetryLaunchStore Launches { get; }
    public string SpoolRoot { get; }

    public TelemetryService(ITelemetryIndex index, IConfiguration configuration)
    {
        _index = index;
        _root = Path.GetFullPath(configuration["Telemetry:StorageRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry"));
        Launches = new TelemetryLaunchStore(configuration["Telemetry:StateRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry-state"));
        var configSpool = configuration["Telemetry:SpoolRoot"];
        var envSpool = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        if (!string.IsNullOrWhiteSpace(configSpool)) ValidateSpool(Path.GetFullPath(configSpool));
        if (!string.IsNullOrEmpty(envSpool)) ValidateSpool(Path.GetFullPath(envSpool));
        var chosen = !string.IsNullOrWhiteSpace(configSpool) ? configSpool : envSpool;
        SpoolRoot = string.IsNullOrWhiteSpace(chosen) ? null : Path.GetFullPath(chosen);
    }

    internal bool ArchiveInside(string spool) => !string.IsNullOrEmpty(spool) && TelemetryPaths.LexicalContains(spool, _root);

    public void ValidateSpool(string spool)
    {
        if (TelemetryPaths.Overlap(_root, spool)) throw new InvalidOperationException("Telemetry archive overlaps the spool root");
    }

    public void ValidateInstallations(IEnumerable<string> serverRoots)
    {
        var configured = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        if (!string.IsNullOrEmpty(configured)) ValidateSpool(Path.GetFullPath(configured));
        if (serverRoots is null) return;
        foreach (var serverRoot in serverRoots)
        {
            if (string.IsNullOrWhiteSpace(serverRoot)) continue;
            ValidateSpool(TelemetryPaths.SpoolRoot(ArmaServerExecutable.PathIn(serverRoot.Trim())));
        }
    }

    public void DeleteAbandonedTemps()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var path in Directory.EnumerateFiles(_root))
            if (TelemetryPaths.IsStoreTemp(Path.GetFileName(path)))
                File.Delete(path);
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
        var tempPath = Path.Combine(_root, TelemetryPaths.TempName());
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
                if (existing is null && await _index.GetLocal(runId, producerId, segNo) is not null) return ("retry", null);
                var filePath = Path.Combine(_root, hash);
                var existed = File.Exists(filePath);
                var repaired = false;
                if (existed)
                {
                    string storedHash;
                    await using (var stored = File.OpenRead(filePath))
                        storedHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, cancellationToken));
                    if (storedHash != hash)
                    {
                        File.Delete(filePath);
                        repaired = true;
                    }
                }

                if (!File.Exists(filePath))
                {
                    File.Move(tempPath, filePath, false);
                    repaired = true;
                }

                TelemetryDiskSync.Sync(_root);

                (string Status, TelemetryReceipt Receipt) Finish((string Status, TelemetryReceipt Receipt) result, bool dropCreated = false)
                {
                    if (!dropCreated || !File.Exists(filePath)) return result;
                    File.Delete(filePath);
                    TelemetryDiskSync.Sync(_root);
                    return result;
                }

                if (existing is not null) return Finish(repaired ? ("retry", null) : ("duplicate", Receipt(existing, "duplicate")));
                var inserted = await _index.Insert(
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
                if (inserted?.Entry is null || inserted.Outcome is not ("inserted" or "found")) return Finish(("retry", null));
                if (inserted.Outcome != "inserted")
                {
                    if (inserted.Entry.Sha256 != hash) return Finish(("conflict", null), !existed);
                    return Finish(repaired ? ("retry", null) : ("duplicate", Receipt(inserted.Entry, "duplicate")));
                }

                if (inserted.Entry.Sha256 != hash) return Finish(("conflict", null), !existed);
                return Finish(("committed", Receipt(inserted.Entry, "committed")));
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
