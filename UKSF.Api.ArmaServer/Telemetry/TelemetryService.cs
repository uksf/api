using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryService(ITelemetryIndex index, IConfiguration configuration)
{
    private const int TokenLifetimeDays = 31;
    private readonly string _root = Path.GetFullPath(configuration["Telemetry:StorageRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry"));

    public async Task<string> IssueToken(string runId, int producerId)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await index.SaveToken(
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

    public Task<bool> ValidToken(string token, string runId, int producerId) => index.ValidToken(HashToken(token), runId, producerId, DateTime.UtcNow);

    private static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool ValidIdentity(string runId) =>
        runId is { Length: > 0 and <= 128 } && runId is not ("." or "..") && runId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public async Task<(string Status, TelemetryReceipt Receipt)> Store(
        string runId,
        int producerId,
        int? segNo,
        string expectedHash,
        Stream body,
        CancellationToken cancellationToken
    )
    {
        if (expectedHash is not { Length: 64 } || expectedHash.Any(c => !char.IsAsciiHexDigitLower(c))) return ("badHash", null);

        var producerPath = Path.Combine(_root, runId, producerId.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(producerPath);
        var tempPath = Path.Combine(producerPath, $".{Guid.NewGuid():N}.tmp");
        var filePath = Path.Combine(producerPath, segNo is null ? "manifest.json" : $"{segNo.Value.ToString(CultureInfo.InvariantCulture)}.seg");
        try
        {
            long bytes;
            string hash;
            await using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int count;
                bytes = 0;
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

            var existing = await index.Get(runId, producerId, segNo);
            if (existing is not null) return existing.Sha256 == hash ? ("duplicate", Receipt(existing, "duplicate")) : ("conflict", null);

            var moved = false;
            try
            {
                File.Move(tempPath, filePath, false);
                moved = true;
            }
            catch (IOException) when (File.Exists(filePath))
            {
                await using var stored = File.OpenRead(filePath);
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, cancellationToken)) != hash) return ("conflict", null);
            }

            TelemetryDiskSync.SyncDirectories(_root, runId, producerPath);
            var entry = await index.Insert(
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
            var status = moved ? "committed" : "duplicate";
            return (status, Receipt(entry, status));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static TelemetryReceipt Receipt(TelemetryEntry entry, string status) => new(entry.RunId, entry.ProducerId, entry.SegNo, entry.Sha256, status);
}
