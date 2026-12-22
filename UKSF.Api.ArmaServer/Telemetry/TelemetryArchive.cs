using System.Security.Cryptography;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed partial class TelemetryService
{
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
        if (!Enabled) return ("retry", null);
        var root = Archive;
        var tempPath = Path.Combine(root, TelemetryPaths.TempName());
        try
        {
            Directory.CreateDirectory(root);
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

            var segment = new SegmentIdentity(runId, producerId, segNo);
            if (TelemetrySegment.Validate(tempPath, cancellationToken) != segment) return ("badFormat", null);
            return await Commit(root, segment, hash, bytes, tempPath, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger?.LogWarning($"Telemetry segment {runId}/{producerId}/{segNo} was not stored: {exception.Message}");
            return ("retry", null);
        }
        finally
        {
            DeleteTemp(tempPath);
        }
    }

    internal async Task<(string Status, TelemetryReceipt Receipt)> StoreValidated(
        SegmentIdentity segment,
        string hash,
        byte[] bytes,
        CancellationToken cancellationToken
    )
    {
        if (!Enabled) return ("retry", null);
        var root = Archive;
        var tempPath = Path.Combine(root, TelemetryPaths.TempName());
        try
        {
            Directory.CreateDirectory(root);
            await using (var temp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await temp.WriteAsync(bytes, cancellationToken);
                temp.Flush(true);
            }

            return await Commit(root, segment, hash, bytes.Length, tempPath, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger?.LogWarning($"Telemetry segment {segment.Run}/{segment.Producer}/{segment.SegNo} was not stored: {exception.Message}");
            return ("retry", null);
        }
        finally
        {
            DeleteTemp(tempPath);
        }
    }

    private async Task<(string Status, TelemetryReceipt Receipt)> Commit(
        string root,
        SegmentIdentity segment,
        string hash,
        long bytes,
        string tempPath,
        CancellationToken cancellationToken
    )
    {
        var (runId, producerId, segNo) = segment;
        using (await TelemetryCommitLocks.Acquire(segment, cancellationToken))
        {
            var existing = await _index.Get(runId, producerId, segNo, cancellationToken);
            if (existing is not null && existing.Sha256 != hash) return ("conflict", null);
            if (existing is null && await _index.GetLocal(runId, producerId, segNo, cancellationToken) is not null) return ("retry", null);
            var filePath = Path.Combine(root, hash);
            var existed = File.Exists(filePath);
            var repaired = existed && !await DurableMatch(filePath, hash, cancellationToken);
            if (repaired) File.Delete(filePath);
            if (!File.Exists(filePath))
            {
                File.Move(tempPath, filePath, false);
                repaired = true;
            }

            TelemetryDiskSync.Sync(root);
            if (existing is not null) return repaired ? ("retry", null) : ("duplicate", Receipt(existing, "duplicate"));
            var inserted = await _index.Insert(
                new TelemetryEntry
                {
                    RunId = runId,
                    ProducerId = producerId,
                    SegNo = segNo,
                    Sha256 = hash,
                    Bytes = bytes,
                    ReceivedAt = DateTime.UtcNow
                },
                cancellationToken
            );
            if (inserted?.Entry is null || inserted.Outcome is not ("inserted" or "found")) return ("retry", null);
            if (inserted.Entry.Sha256 != hash)
            {
                if (!existed) Unpublish(root, filePath);
                return ("conflict", null);
            }

            if (inserted.Outcome == "inserted") return ("committed", Receipt(inserted.Entry, "committed"));
            return repaired ? ("retry", null) : ("duplicate", Receipt(inserted.Entry, "duplicate"));
        }
    }

    private static async Task<bool> DurableMatch(string filePath, string hash, CancellationToken cancellationToken)
    {
        await using var stored = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var storedHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stored, cancellationToken));
        if (storedHash != hash) return false;
        stored.Flush(true);
        return true;
    }

    private static void Unpublish(string root, string filePath)
    {
        if (!File.Exists(filePath)) return;
        File.Delete(filePath);
        TelemetryDiskSync.Sync(root);
    }

    private void DeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
        catch (Exception exception)
        {
            Logger?.LogWarning($"Telemetry temp {tempPath} was not deleted: {exception.Message}");
        }
    }

    private static TelemetryReceipt Receipt(TelemetryEntry entry, string status) => new(entry.RunId, entry.ProducerId, entry.SegNo, entry.Sha256, status);
}
