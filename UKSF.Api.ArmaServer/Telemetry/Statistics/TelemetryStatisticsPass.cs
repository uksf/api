using System.Security.Cryptography;
using System.Text;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsPass(TelemetryStatisticsStore store, Func<string> archive, IUksfLogger logger = null)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(7);

    public async Task<TelemetryStatisticsResult> Compute(IEnumerable<string> runIds, CancellationToken cancellationToken)
    {
        var runs = new List<TelemetryStatisticsResult>();
        foreach (var runId in runIds) runs.Add(From(await store.Segments(runId, cancellationToken)));
        return runs.Count == 1 ? runs[0] : TelemetryStatisticsSum.Sum(runs);
    }

    public async Task<List<string>> Run(DateTime now, CancellationToken cancellationToken)
    {
        var rebuilt = new List<string>();
        if (archive() is null) return rebuilt;
        foreach (var runId in await store.RunsReceivedSince(now - Lookback, cancellationToken))
        {
            var segments = await store.Segments(runId, cancellationToken);
            if (segments.Max(x => x.ReceivedAt) > now - Quiet) continue;
            var fingerprint = Fingerprint(segments);
            if ((await store.Build(runId, cancellationToken))?.Fingerprint == fingerprint) continue;
            TelemetryStatisticsResult result;
            try
            {
                result = From(segments);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var operation = exception is IOException or InvalidDataException ? "reading segments" : "building statistics";
                logger?.LogError($"Telemetry statistics run {runId} failed while {operation}: {exception.Message}");
                continue;
            }

            try
            {
                await store.Save(runId, fingerprint, result, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger?.LogError($"Telemetry statistics run {runId} failed while saving statistics: {exception.Message}");
                continue;
            }

            rebuilt.Add(runId);
        }

        return rebuilt;
    }

    private TelemetryStatisticsResult From(IEnumerable<TelemetryEntry> segments)
    {
        var groups = segments.GroupBy(segment => segment.ProducerId).OrderBy(group => group.Key).Select(group => group.ToList()).ToList();
        return TelemetryStatistics.BuildReaders(groups.Select(group => (Func<IEnumerable<TelemetryRow>>)(() => Rows(group))).ToList());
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
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', segments.Select(x => $"{x.ProducerId}/{x.SegNo}/{x.Sha256}")))));
}
