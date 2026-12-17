using System.Security.Cryptography;
using System.Text;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsPass(TelemetryStatisticsStore store, Func<string> archive)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(7);

    public async Task<TelemetryStatisticsResult> Compute(IEnumerable<string> runIds, CancellationToken cancellationToken)
    {
        var runs = new List<IEnumerable<TelemetryRow>>();
        foreach (var runId in runIds) runs.Add(Rows(await store.Segments(runId, cancellationToken)));
        return TelemetryStatistics.Build(runs);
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
            if (await store.RefuseLegacy(runId, fingerprint, cancellationToken)) continue;
            await store.Save(runId, fingerprint, TelemetryStatistics.Build([Rows(segments)]), cancellationToken);
            rebuilt.Add(runId);
        }

        return rebuilt;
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
