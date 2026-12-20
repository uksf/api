namespace UKSF.Api.ArmaServer.ResourceMonitor;

public record CpuTimes(long Busy, long Total);

public record RawDisk(string Mount, string Device, long? TotalBytes, long? FreeBytes, long? SectorsRead, long? SectorsWritten, int? TempMilli);

public record RawNet(string Name, long RxBytes, long TxBytes);

public record RawGroup(
    string Name,
    string Kind,
    string Path,
    long? UsageUsec,
    long? MemBytes,
    long? ReadBytes,
    long? WriteBytes,
    int? Tasks,
    int? VcpuAllocated,
    long? MemAllocatedBytes,
    bool Stopped
);

public record RawThread(int Tid, string Comm, char State, long CpuTicks);

public record RawProcess(
    int Pid,
    string Comm,
    char State,
    long CpuTicks,
    DateTime Started,
    long RssBytes,
    IReadOnlyList<string> Argv,
    string Cgroup,
    IReadOnlyList<RawThread> Threads,
    string BootId = null,
    long? StartTicks = null
)
{
    public string Key => $"{Pid}:{Started.Ticks}";

    public bool InDiskSleep => State == 'D' || Threads.Any(thread => thread.State == 'D');
}

public class RawSnapshot
{
    public DateTime At { get; init; }
    public int Cpus { get; init; }
    public CpuTimes CpuTotal { get; init; }
    public IReadOnlyList<CpuTimes> CpuCores { get; init; } = [];
    public IReadOnlyList<int?> CoreKhz { get; init; } = [];
    public long MemTotalBytes { get; init; }
    public long MemAvailableBytes { get; init; }
    public long SwapTotalBytes { get; init; }
    public long SwapFreeBytes { get; init; }
    public double? PsiCpu { get; init; }
    public double? PsiMemory { get; init; }
    public double? PsiIo { get; init; }
    public int? TctlMilli { get; init; }
    public IReadOnlyList<RawDisk> Disks { get; init; } = [];
    public IReadOnlyList<RawNet> Nets { get; init; } = [];
    public IReadOnlyList<RawGroup> Groups { get; init; } = [];
    public IReadOnlyDictionary<int, RawProcess> Processes { get; init; } = new Dictionary<int, RawProcess>();
}
