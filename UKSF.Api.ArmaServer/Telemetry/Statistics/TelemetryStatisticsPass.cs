using System.Security.Cryptography;
using System.Text;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsPass(TelemetryStatisticsStore store, Func<string> archive, IUksfLogger logger)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(7);
    private readonly BuildGate _gate = new();

    internal int GateWaiting => _gate.Waiting;

    public async Task<TelemetryStatisticsResult> Compute(IEnumerable<string> runIds, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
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
        await _gate.WaitAsync(cancellationToken);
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
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', segments.Select(x => $"{x.ProducerId}/{x.SegNo}/{x.Sha256}")))));

    private sealed class BuildGate
    {
        private readonly object _lock = new();
        private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
        private bool _held;

        internal int Waiting
        {
            get
            {
                lock (_lock) return _waiters.Count;
            }
        }

        internal Task WaitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TaskCompletionSource<bool> waiter;
            lock (_lock)
            {
                if (!_held)
                {
                    _held = true;
                    return Task.CompletedTask;
                }

                waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue(waiter);
            }

            if (cancellationToken.CanBeCanceled) cancellationToken.Register(() => Cancel(waiter, cancellationToken));
            return waiter.Task;
        }

        internal void Release()
        {
            TaskCompletionSource<bool> next;
            lock (_lock)
            {
                if (_waiters.Count == 0)
                {
                    _held = false;
                    return;
                }

                next = _waiters.Dequeue();
            }

            next.TrySetResult(true);
        }

        private void Cancel(TaskCompletionSource<bool> waiter, CancellationToken cancellationToken)
        {
            var removed = false;
            lock (_lock)
            {
                var kept = new Queue<TaskCompletionSource<bool>>();
                while (_waiters.Count > 0)
                {
                    var item = _waiters.Dequeue();
                    if (!removed && item == waiter)
                    {
                        removed = true;
                        continue;
                    }

                    kept.Enqueue(item);
                }

                while (kept.Count > 0) _waiters.Enqueue(kept.Dequeue());
            }

            if (removed) waiter.TrySetCanceled(cancellationToken);
        }
    }
}
