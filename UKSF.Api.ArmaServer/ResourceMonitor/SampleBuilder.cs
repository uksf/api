namespace UKSF.Api.ArmaServer.ResourceMonitor;

public static class SampleBuilder
{
    private const long Mebibyte = 1024 * 1024;
    private const long SectorBytes = 512;

    public static bool IsBaseline(RawSnapshot previous, RawSnapshot current, int interval) =>
        previous is not null && current.At > previous.At && current.At - previous.At <= TimeSpan.FromSeconds(interval * 2 + 1);

    public static ResourceSample Build(RawSnapshot previous, RawSnapshot current, IReadOnlyList<ArmaInstance> arma, int interval)
    {
        var baseline = IsBaseline(previous, current, interval) ? previous : null;
        var seconds = baseline is null ? 0 : (current.At - baseline.At).TotalSeconds;
        var sample = new ResourceSample
        {
            At = current.At,
            Interval = interval,
            Host = BuildHost(baseline, current, seconds)
        };

        var previousGroups = baseline?.Groups.ToDictionary(group => group.Name) ?? [];
        foreach (var group in current.Groups)
        {
            var before = previousGroups.GetValueOrDefault(group.Name);
            sample.Groups.Add(
                new GroupSample
                {
                    Name = group.Name,
                    Kind = group.Kind,
                    Cpu = Rate(before?.UsageUsec, group.UsageUsec, seconds * 10_000),
                    MemMiB = group.MemBytes is { } memory ? (int)(memory / Mebibyte) : null,
                    ReadKiBs = Rate(before?.ReadBytes, group.ReadBytes, seconds * 1024),
                    WriteKiBs = Rate(before?.WriteBytes, group.WriteBytes, seconds * 1024),
                    Tasks = group.Tasks,
                    VcpuAllocated = group.VcpuAllocated,
                    MemAllocatedMiB = group.MemAllocatedBytes is { } allocated ? (int)(allocated / Mebibyte) : null,
                    Stopped = group.Stopped
                }
            );
        }

        var armaByPid = arma.ToDictionary(instance => instance.Process.Pid);
        foreach (var process in current.Processes.Values)
        {
            var before = baseline?.Processes.GetValueOrDefault(process.Pid) is { } candidate && candidate.Started == process.Started ? candidate : null;
            sample.Processes.Add(
                new ProcessSample
                {
                    Pid = process.Pid,
                    Name = process.Comm,
                    Cpu = Rate(before?.CpuTicks, process.CpuTicks, seconds),
                    RssMiB = (int)(process.RssBytes / Mebibyte),
                    State = process.InDiskSleep ? 'D' : process.State,
                    Blocked = Blocked(process),
                    Group = armaByPid.ContainsKey(process.Pid) ? "arma" : GroupOf(process, current.Groups)
                }
            );
        }

        var processCpu = sample.Processes.ToDictionary(process => process.Pid, process => process.Cpu);
        foreach (var instance in arma)
        {
            var before = baseline?.Processes.GetValueOrDefault(instance.Process.Pid) is { } candidate && candidate.Started == instance.Process.Started
                ? candidate.Threads.ToDictionary(thread => thread.Tid)
                : null;
            var threads = instance.Process.Threads
                                  .Select(thread => (thread, cpu: Rate(before?.GetValueOrDefault(thread.Tid)?.CpuTicks, thread.CpuTicks, seconds)))
                                  .ToList();
            var busiest = threads.Where(entry => entry.thread.Tid != instance.Process.Pid && entry.cpu is not null)
                                 .OrderByDescending(entry => entry.cpu)
                                 .Select(entry => ((RawThread Thread, int? Cpu)?)entry)
                                 .FirstOrDefault();
            sample.Arma.Add(
                new ArmaSample
                {
                    Series = instance.Series,
                    Label = instance.Label,
                    Run = instance.RunKey,
                    Managed = instance.Managed,
                    Role = instance.Role,
                    Pid = instance.Process.Pid,
                    Started = instance.Process.Started,
                    Cpu = processCpu.GetValueOrDefault(instance.Process.Pid),
                    RssMiB = (int)(instance.Process.RssBytes / Mebibyte),
                    MainThread = threads.FirstOrDefault(entry => entry.thread.Tid == instance.Process.Pid).cpu,
                    BusiestOther = busiest?.Cpu,
                    BusiestOtherName = busiest?.Thread.Comm,
                    Players = instance.Players,
                    State = instance.State
                }
            );
        }

        sample.Groups.Add(Other(sample, current));
        return sample;
    }

    private static HostSample BuildHost(RawSnapshot baseline, RawSnapshot current, double seconds)
    {
        var previousDisks = baseline?.Disks.ToDictionary(disk => disk.Mount) ?? [];
        var previousNets = baseline?.Nets.ToDictionary(net => net.Name) ?? [];
        return new HostSample
        {
            Cpus = current.Cpus,
            Cpu = CpuShare(baseline?.CpuTotal, current.CpuTotal, current.Cpus * 100),
            Cores = current.CpuCores.Select((core, index) => CpuShare(baseline?.CpuCores.ElementAtOrDefault(index), core, 100)).ToList(),
            CoreMhz = current.CoreKhz.Select(khz => khz / 1000).ToList(),
            MemTotalMiB = (int)(current.MemTotalBytes / Mebibyte),
            MemAvailableMiB = (int)(current.MemAvailableBytes / Mebibyte),
            SwapTotalMiB = (int)(current.SwapTotalBytes / Mebibyte),
            SwapUsedMiB = (int)((current.SwapTotalBytes - current.SwapFreeBytes) / Mebibyte),
            PsiCpu = Hundredths(current.PsiCpu),
            PsiMemory = Hundredths(current.PsiMemory),
            PsiIo = Hundredths(current.PsiIo),
            Tctl = Tenths(current.TctlMilli),
            Disks = current.Disks.Select(disk =>
                               {
                                   var before = previousDisks.GetValueOrDefault(disk.Mount);
                                   return new DiskSample
                                   {
                                       Mount = disk.Mount,
                                       TotalMiB = disk.TotalBytes is { } total ? (int)(total / Mebibyte) : null,
                                       FreeMiB = disk.FreeBytes is { } free ? (int)(free / Mebibyte) : null,
                                       ReadKiBs = Rate(before?.SectorsRead, disk.SectorsRead, seconds * 1024.0 / SectorBytes),
                                       WriteKiBs = Rate(before?.SectorsWritten, disk.SectorsWritten, seconds * 1024.0 / SectorBytes),
                                       Temp = Tenths(disk.TempMilli)
                                   };
                               }
                           )
                           .ToList(),
            Nets = current.Nets.Select(net => new NetSample
                              {
                                  Name = net.Name,
                                  RxKiBs = Rate(previousNets.GetValueOrDefault(net.Name)?.RxBytes, net.RxBytes, seconds * 1024),
                                  TxKiBs = Rate(previousNets.GetValueOrDefault(net.Name)?.TxBytes, net.TxBytes, seconds * 1024)
                              }
                          )
                          .ToList()
        };
    }

    private static GroupSample Other(ResourceSample sample, RawSnapshot current)
    {
        var outsideArma = sample.Processes.Where(process => process.Group == "arma")
                                .Where(process => GroupOf(current.Processes[process.Pid], current.Groups) == "other")
                                .ToList();
        var groups = sample.Groups.Where(group => !group.Stopped).ToList();
        int? cpu = sample.Host.Cpu is { } hostCpu
            ? Math.Max(0, hostCpu - groups.Sum(group => group.Cpu ?? 0) - outsideArma.Sum(process => process.Cpu ?? 0))
            : null;
        var used = sample.Host.MemTotalMiB - sample.Host.MemAvailableMiB;
        var memory = Math.Max(0, used - groups.Sum(group => group.MemMiB ?? 0) - outsideArma.Sum(process => process.RssMiB));
        return new GroupSample
        {
            Name = "other",
            Kind = GroupKinds.Other,
            Cpu = cpu,
            MemMiB = memory
        };
    }

    private static string GroupOf(RawProcess process, IReadOnlyList<RawGroup> groups) =>
        groups.FirstOrDefault(group => group.Path is not null && process.Cgroup.StartsWith($"/{group.Path}/") ||
                                       group.Path is not null && process.Cgroup == $"/{group.Path}"
              )
              ?.Name ??
        "other";

    private static string Blocked(RawProcess process)
    {
        var blocked = process.Threads.Where(thread => thread.State == 'D').ToList();
        if (blocked.Count == 0)
        {
            return process.State == 'D' ? process.Comm : null;
        }

        return blocked.Count == 1 ? blocked[0].Comm : $"{blocked[0].Comm} +{blocked.Count - 1}";
    }

    private static int? CpuShare(CpuTimes before, CpuTimes after, int scale)
    {
        if (before is null || after is null || after.Total <= before.Total)
        {
            return null;
        }

        return (int)Math.Round((double)(after.Busy - before.Busy) / (after.Total - before.Total) * scale);
    }

    private static int? Rate(long? before, long? after, double divisor)
    {
        if (before is null || after is null || divisor <= 0 || after < before)
        {
            return null;
        }

        return (int)Math.Round((after.Value - before.Value) / divisor);
    }

    private static int? Hundredths(double? value) => value is null ? null : (int)Math.Round(value.Value * 100);

    private static int? Tenths(int? milli) => milli is null ? null : (int)Math.Round(milli.Value / 100.0);
}
