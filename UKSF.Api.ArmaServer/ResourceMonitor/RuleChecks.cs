namespace UKSF.Api.ArmaServer.ResourceMonitor;

public static class Thresholds
{
    public const int ArmaMainThreadRed = 90;
    public const int ArmaMainThreadHoldSeconds = 30;
    public const int ArmaStuckBelow = 2;
    public const int ArmaStuckHoldSeconds = 60;
    public const int DiskSleepHoldSeconds = 30;
    public const int HostCpuPercentAmber = 85;
    public const int HostCpuHoldSeconds = 60;
    public const int PsiCpuAmberHundredths = 2000;
    public const int PsiCpuHoldSeconds = 30;
    public const int MemoryAvailablePercentAmber = 10;
    public const int SwapGrowthMiB = 256;
    public static readonly TimeSpan SwapGrowthWindow = TimeSpan.FromMinutes(5);
    public const int PsiMemoryRedHundredths = 500;
    public const int VmCpuPercentAmber = 90;
    public const int VmCpuHoldSeconds = 600;
    public const int DiskFreePercentAmber = 15;
    public const int DiskFreePercentRed = 5;
    public const int TctlAmberTenths = 900;
    public const int NvmeAmberTenths = 700;
    public const int OtherProcessCentiCores = 100;
    public const int OtherProcessHoldSeconds = 60;
    public const int RssGrowthMiB = 1024;
    public static readonly TimeSpan RssGrowthWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RssGrowthWarmUp = TimeSpan.FromMinutes(15);
}

public static class Rules
{
    public const string ArmaMainThread = "arma-main-thread";
    public const string ArmaStuck = "arma-stuck";
    public const string DiskSleep = "disk-sleep";
    public const string HostCpu = "host-cpu";
    public const string PsiCpu = "psi-cpu";
    public const string MemoryAvailable = "memory-available";
    public const string SwapGrowth = "swap-growth";
    public const string PsiMemory = "psi-memory";
    public const string VmCpu = "vm-cpu";
    public const string DiskFree = "disk-free";
    public const string Tctl = "tctl";
    public const string NvmeTemp = "nvme-temp";
    public const string ProcessCpu = "process-cpu";
    public const string RssGrowth = "rss-growth";

    public static readonly HashSet<string> LowerIsWorse = [ArmaStuck, MemoryAvailable, DiskFree];
}

public record RuleCheck(string Rule, string Target, string Label, string Level, int? Value, int HoldSeconds, string Detail = null)
{
    public string Key => $"{Rule}|{Target}";
}

public static class RuleChecks
{
    public static IEnumerable<RuleCheck> For(ResourceSample sample, WindowHistory windows)
    {
        var host = sample.Host;
        yield return Over(
            Rules.HostCpu,
            "host",
            "Host CPU",
            host.Cpu is { } cpu && host.Cpus > 0 ? cpu / host.Cpus : null,
            Thresholds.HostCpuPercentAmber,
            AlertLevels.Amber,
            Thresholds.HostCpuHoldSeconds
        );
        yield return Above(
            Rules.PsiCpu,
            "host",
            "CPU pressure",
            host.PsiCpu,
            Thresholds.PsiCpuAmberHundredths,
            AlertLevels.Amber,
            Thresholds.PsiCpuHoldSeconds
        );
        yield return Above(Rules.PsiMemory, "host", "Memory pressure", host.PsiMemory, Thresholds.PsiMemoryRedHundredths, AlertLevels.Red);
        var available = host.MemTotalMiB > 0 ? host.MemAvailableMiB * 100 / host.MemTotalMiB : (int?)null;
        yield return Level(
            Rules.MemoryAvailable,
            "host",
            "Available memory",
            available,
            available < Thresholds.MemoryAvailablePercentAmber ? AlertLevels.Amber : null
        );
        var swapGrowth = windows.Growth("swap", sample.At, host.SwapUsedMiB, Thresholds.SwapGrowthWindow);
        yield return Above(Rules.SwapGrowth, "host", "Swap use", swapGrowth, Thresholds.SwapGrowthMiB, AlertLevels.Amber);
        yield return Over(Rules.Tctl, "host", "CPU temperature", host.Tctl, Thresholds.TctlAmberTenths, AlertLevels.Amber, 0);

        foreach (var disk in host.Disks)
        {
            var free = disk is { TotalMiB: > 0, FreeMiB: not null } ? (int)((long)disk.FreeMiB.Value * 100 / disk.TotalMiB.Value) : (int?)null;
            var level = free < Thresholds.DiskFreePercentRed ? AlertLevels.Red :
                free < Thresholds.DiskFreePercentAmber       ? AlertLevels.Amber : null;
            yield return Level(Rules.DiskFree, disk.Mount, $"{disk.Mount} free space", free, level);
            yield return Over(Rules.NvmeTemp, disk.Mount, $"{disk.Mount} disk temperature", disk.Temp, Thresholds.NvmeAmberTenths, AlertLevels.Amber, 0);
        }

        foreach (var vm in sample.Groups.Where(group => group.Kind == GroupKinds.Vm && group is { Stopped: false, VcpuAllocated: > 0 }))
        {
            var percent = vm.Cpu is { } vmCpu ? vmCpu / vm.VcpuAllocated.Value : (int?)null;
            yield return Above(Rules.VmCpu, vm.Name, $"VM {vm.Name}", percent, Thresholds.VmCpuPercentAmber, AlertLevels.Amber, Thresholds.VmCpuHoldSeconds);
        }

        foreach (var arma in sample.Arma)
        {
            yield return Over(
                Rules.ArmaMainThread,
                arma.Series,
                arma.Label,
                arma.MainThread,
                Thresholds.ArmaMainThreadRed,
                AlertLevels.Red,
                Thresholds.ArmaMainThreadHoldSeconds
            );
            if (arma is { Managed: true, Role: ArmaRoles.Server })
            {
                var stuck = arma.Players is > 0 && arma.MainThread is { } main ? main : (int?)null;
                var level = stuck < Thresholds.ArmaStuckBelow ? AlertLevels.Red : null;
                yield return new RuleCheck(Rules.ArmaStuck, arma.Series, arma.Label, level, stuck, Thresholds.ArmaStuckHoldSeconds, $"{arma.Players} players");
            }
        }

        var vms = sample.Groups.Where(group => group.Kind == GroupKinds.Vm).Select(group => group.Name).ToHashSet();
        foreach (var process in sample.Processes)
        {
            var target = $"{process.Pid}";
            var label = $"{process.Name} ({process.Pid})";
            yield return new RuleCheck(
                Rules.DiskSleep,
                target,
                label,
                process.State == 'D' ? AlertLevels.Amber : null,
                null,
                Thresholds.DiskSleepHoldSeconds,
                process.Blocked
            );
            if (process.Group != "arma" && !vms.Contains(process.Group))
            {
                yield return Above(
                    Rules.ProcessCpu,
                    target,
                    label,
                    process.Cpu,
                    Thresholds.OtherProcessCentiCores,
                    AlertLevels.Amber,
                    Thresholds.OtherProcessHoldSeconds
                );
            }

            var rssGrowth = windows.Growth(
                $"rss:{process.Pid}:{process.Name}",
                sample.At,
                process.RssMiB,
                Thresholds.RssGrowthWindow,
                Thresholds.RssGrowthWarmUp
            );
            yield return Above(Rules.RssGrowth, target, label, rssGrowth, Thresholds.RssGrowthMiB, AlertLevels.Amber);
        }
    }

    private static RuleCheck Over(string rule, string target, string label, int? value, int threshold, string level, int hold) =>
        new(rule, target, label, value >= threshold ? level : null, value, hold);

    private static RuleCheck Above(string rule, string target, string label, int? value, int threshold, string level, int hold = 0) =>
        new(rule, target, label, value > threshold ? level : null, value, hold);

    private static RuleCheck Level(string rule, string target, string label, int? value, string level) => new(rule, target, label, level, value, 0);
}

public class WindowHistory
{
    private readonly Dictionary<string, DateTime> _firstSeen = [];
    private readonly Dictionary<string, Queue<(DateTime At, int Value)>> _series = [];
    private HashSet<string> _touched = [];

    public int? Growth(string key, DateTime at, int value, TimeSpan window, TimeSpan warmUp = default)
    {
        _touched.Add(key);
        _firstSeen.TryAdd(key, at);
        if (at - _firstSeen[key] < warmUp)
        {
            return null;
        }

        if (!_series.TryGetValue(key, out var history))
        {
            history = new Queue<(DateTime, int)>();
            _series[key] = history;
        }

        history.Enqueue((at, value));
        while (history.Count > 1 && history.ElementAt(1).At <= at - window)
        {
            history.Dequeue();
        }

        var oldest = history.Peek();
        return oldest.At <= at - window ? value - oldest.Value : null;
    }

    public void Prune()
    {
        foreach (var key in _firstSeen.Keys.Except(_touched).ToList())
        {
            _firstSeen.Remove(key);
            _series.Remove(key);
        }

        _touched = [];
    }
}
