using System.Security.Cryptography;
using System.Text;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsPass(TelemetryStatisticsStore store, Func<string> archive, IUksfLogger logger)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(7);
    private const string FingerprintVersion = "3";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _waiting;

    internal int GateWaiting => Volatile.Read(ref _waiting);

    public async Task<TelemetryStatisticsResult> Compute(IEnumerable<string> runIds, CancellationToken cancellationToken)
    {
        await Enter(cancellationToken);
        try
        {
            if (archive() is null) return null;
            var runs = new List<TelemetryStatisticsResult>();
            foreach (var runId in runIds) runs.Add(From(await store.Segments(runId, cancellationToken)));
            return runs.Count == 1 ? runs[0] : TelemetryStatisticsSum.Sum(runs);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<string>> Run(DateTime now, CancellationToken cancellationToken)
    {
        var rebuilt = new List<string>();
        if (archive() is null) return rebuilt;
        await Enter(cancellationToken);
        try
        {
            foreach (var runId in await store.RunsReceivedSince(now - Lookback, cancellationToken))
            {
                var step = "listing segments";
                try
                {
                    var segments = await store.Segments(runId, cancellationToken);
                    step = "reading segments";
                    if (segments.Count == 0) throw new InvalidOperationException("segment list is empty");
                    if (segments.Max(x => x.ReceivedAt) > now - Quiet) continue;
                    var fingerprint = Fingerprint(segments);
                    step = "reading the build marker";
                    if ((await store.Build(runId, cancellationToken))?.Fingerprint == fingerprint) continue;
                    step = "building statistics";
                    var result = From(segments);
                    result.Mission.TelemetryRun = runId;
                    result.Mission.TelemetrySegments = segments.Count;
                    step = "saving statistics";
                    await store.Save(runId, fingerprint, result, cancellationToken);
                    rebuilt.Add(runId);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    if (exception is TelemetryDecodeException) step = "decoding segments";
                    else if (step != "saving statistics" && exception is IOException or InvalidDataException) step = "reading segments";
                    logger.LogError($"Telemetry statistics run {runId} failed while {step}: {exception.Message}");
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        return rebuilt;
    }

    private TelemetryStatisticsResult From(IReadOnlyList<TelemetryEntry> segments)
    {
        var groups = segments.GroupBy(segment => segment.ProducerId).OrderBy(group => group.Key).Select(group => group.ToList()).ToList();
        var coverage = segments.Select(segment => (segment.ProducerId, segment.SegNo)).ToList();
        return TelemetryStatistics.BuildReaders(groups.Select(group => (Func<IEnumerable<TelemetryRow>>)(() => Rows(group))).ToList(), coverage);
    }

    private IEnumerable<TelemetryRow> Rows(IEnumerable<TelemetryEntry> segments)
    {
        foreach (var segment in segments)
        {
            using var stream = File.OpenRead(Path.Combine(archive(), segment.Sha256));
            foreach (var row in TelemetryRows.Read(stream)) yield return row;
        }
    }

    private static string Fingerprint(IEnumerable<TelemetryEntry> segments) =>
        Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(FingerprintVersion + "\n" + string.Join('\n', segments.Select(x => $"{x.ProducerId}/{x.SegNo}/{x.Sha256}"))))
        );

    private async Task Enter(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _waiting);
        try
        {
            await _gate.WaitAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }
}
