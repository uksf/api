using System.Globalization;
using System.Text.RegularExpressions;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public record HostRoots(string Proc, string Sys, string Cgroup)
{
    public static readonly HostRoots Linux = new("/proc", "/sys", "/sys/fs/cgroup");
}

public delegate (long Total, long Free)? DiskSpace(string mount);

public partial class HostReader(HostRoots roots, DiskSpace diskSpace)
{
    public static readonly string[] Mounts = ["/", "/data"];
    public static readonly string[] Nics = ["enp6s0", "tailscale0"];

    private readonly ProcessReader _processes = new(roots);
    private Dictionary<string, string> _mountDevices;

    public static (long Total, long Free)? DriveSpace(string mount)
    {
        try
        {
            var drive = new DriveInfo(mount);
            return (drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public RawSnapshot Read(DateTime at)
    {
        var (total, cores) = ReadCpu();
        var memory = ReadKeyValues(Path.Combine(roots.Proc, "meminfo"));
        var processes = _processes.ReadProcesses();
        return new RawSnapshot
        {
            At = at,
            Cpus = cores.Count,
            CpuTotal = total,
            CpuCores = cores,
            CoreKhz = Enumerable.Range(0, cores.Count).Select(ReadCoreKhz).ToList(),
            MemTotalBytes = memory.GetValueOrDefault("MemTotal") * 1024,
            MemAvailableBytes = memory.GetValueOrDefault("MemAvailable") * 1024,
            SwapTotalBytes = memory.GetValueOrDefault("SwapTotal") * 1024,
            SwapFreeBytes = memory.GetValueOrDefault("SwapFree") * 1024,
            PsiCpu = ReadPsi("cpu"),
            PsiMemory = ReadPsi("memory"),
            PsiIo = ReadPsi("io"),
            TctlMilli = ReadHwmonTemp(Path.Combine(roots.Sys, "class", "hwmon"), "k10temp", "Tctl"),
            Disks = ReadDisks(),
            Nets = ReadNets(),
            Groups = _processes.ReadGroups(processes),
            Processes = processes
        };
    }

    private int? ReadCoreKhz(int cpu)
    {
        var text = TryRead(Path.Combine(roots.Sys, "devices", "system", "cpu", $"cpu{cpu}", "cpufreq", "scaling_cur_freq"));
        return int.TryParse(text?.Trim(), out var khz) ? khz : null;
    }

    private (CpuTimes Total, List<CpuTimes> Cores) ReadCpu()
    {
        CpuTimes total = null;
        List<CpuTimes> cores = [];
        foreach (var line in File.ReadLines(Path.Combine(roots.Proc, "stat")))
        {
            if (!line.StartsWith("cpu"))
            {
                continue;
            }

            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var values = fields.Skip(1).Take(8).Select(long.Parse).ToArray();
            var times = new CpuTimes(values.Sum() - values[3] - values[4], values.Sum());
            if (fields[0] == "cpu")
            {
                total = times;
            }
            else
            {
                cores.Add(times);
            }
        }

        return (total, cores);
    }

    private static Dictionary<string, long> ReadKeyValues(string path)
    {
        return File.ReadLines(path)
                   .Select(line => line.Split(':', 2))
                   .Where(parts => parts.Length == 2)
                   .ToDictionary(parts => parts[0].Trim(), parts => long.TryParse(parts[1].Trim().Split(' ')[0], out var value) ? value : 0);
    }

    private double? ReadPsi(string resource)
    {
        var line = TryRead(Path.Combine(roots.Proc, "pressure", resource))?.Split('\n').FirstOrDefault(row => row.StartsWith("some "));
        var avg10 = line?.Split(' ').FirstOrDefault(part => part.StartsWith("avg10="));
        return avg10 is null ? null : double.Parse(avg10["avg10=".Length..], CultureInfo.InvariantCulture);
    }

    private static int? ReadHwmonTemp(string hwmonParent, string name, string label)
    {
        if (!Directory.Exists(hwmonParent))
        {
            return null;
        }

        foreach (var hwmon in Directory.EnumerateDirectories(hwmonParent, "hwmon*"))
        {
            if (name is not null && TryRead(Path.Combine(hwmon, "name"))?.Trim() != name)
            {
                continue;
            }

            foreach (var labelFile in Directory.EnumerateFiles(hwmon, "temp*_label"))
            {
                if (TryRead(labelFile)?.Trim() == label && int.TryParse(TryRead(labelFile.Replace("_label", "_input"))?.Trim(), out var milli))
                {
                    return milli;
                }
            }
        }

        return null;
    }

    private List<RawDisk> ReadDisks()
    {
        _mountDevices ??= ReadMountDevices();
        var stats = (TryRead(Path.Combine(roots.Proc, "diskstats")) ?? "").Split('\n')
                                                                          .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                                                                          .Where(fields => fields.Length > 9)
                                                                          .GroupBy(fields => fields[2])
                                                                          .ToDictionary(group => group.Key, group => group.First());
        return Mounts.Select(mount =>
                         {
                             var device = _mountDevices.GetValueOrDefault(mount);
                             var stat = device is null ? null : stats.GetValueOrDefault(device);
                             var space = device is null ? null : diskSpace(mount);
                             var disk = device is null ? null : PartitionSuffix().Replace(device, "");
                             return new RawDisk(
                                 mount,
                                 device,
                                 space?.Total,
                                 space?.Free,
                                 stat is null ? null : long.Parse(stat[5]),
                                 stat is null ? null : long.Parse(stat[9]),
                                 disk is null ? null : ReadHwmonTemp(Path.Combine(roots.Sys, "block", disk, "device"), null, "Composite")
                             );
                         }
                     )
                     .ToList();
    }

    private Dictionary<string, string> ReadMountDevices()
    {
        Dictionary<string, string> devices = [];
        foreach (var line in (TryRead(Path.Combine(roots.Proc, "self", "mountinfo")) ?? "").Split('\n'))
        {
            var halves = line.Split(" - ");
            var fields = halves[0].Split(' ');
            if (halves.Length < 2 || fields.Length < 5 || !Mounts.Contains(fields[4]))
            {
                continue;
            }

            var source = halves[1].Split(' ').ElementAtOrDefault(1);
            if (source?.StartsWith("/dev/") == true)
            {
                devices[fields[4]] = Path.GetFileName(source);
            }
        }

        return devices;
    }

    private List<RawNet> ReadNets()
    {
        List<RawNet> nets = [];
        foreach (var line in (TryRead(Path.Combine(roots.Proc, "net", "dev")) ?? "").Split('\n'))
        {
            var parts = line.Split(':', 2);
            if (parts.Length < 2 || !Nics.Contains(parts[0].Trim()))
            {
                continue;
            }

            var fields = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            nets.Add(new RawNet(parts[0].Trim(), long.Parse(fields[0]), long.Parse(fields[8])));
        }

        return nets;
    }

    internal static string TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(?<=\d)p\d+$")]
    private static partial Regex PartitionSuffix();
}
