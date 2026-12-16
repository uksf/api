namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryCommitLocks
{
    private static readonly Dictionary<SegmentIdentity, Holder> Holders = [];

    public static async Task<IDisposable> Acquire(SegmentIdentity segment, CancellationToken cancellationToken)
    {
        Holder holder;
        lock (Holders)
        {
            if (!Holders.TryGetValue(segment, out holder))
            {
                holder = new Holder(segment);
                Holders[segment] = holder;
            }

            holder.Users++;
        }

        try
        {
            await holder.Gate.WaitAsync(cancellationToken);
            return holder;
        }
        catch
        {
            Leave(holder);
            throw;
        }
    }

    private static void Leave(Holder holder)
    {
        lock (Holders)
        {
            if (--holder.Users == 0) Holders.Remove(holder.Segment);
        }
    }

    private sealed class Holder(SegmentIdentity segment) : IDisposable
    {
        public SegmentIdentity Segment { get; } = segment;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int Users { get; set; }

        public void Dispose()
        {
            Gate.Release();
            Leave(this);
        }
    }
}
