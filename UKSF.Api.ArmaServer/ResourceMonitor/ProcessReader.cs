namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class ProcessReader(HostRoots roots)
{
    public static readonly (string Name, string Path)[] Services =
    [
        ("mongod", "system.slice/mongod.service"),
        ("caddy", "system.slice/caddy.service"),
        ("ocap", "system.slice/ocap.service"),
        ("teamspeak", "system.slice/teamspeak.service"),
        ("clacksd", "system.slice/clacksd.service"),
        ("libvirtd", "system.slice/libvirtd.service"),
        ("uksf-api@prod", @"system.slice/system-uksf\x2dapi.slice/uksf-api@prod.service"),
        ("uksf-api@dev", @"system.slice/system-uksf\x2dapi.slice/uksf-api@dev.service"),
        ("user.slice", "user.slice")
    ];

    public static readonly string[] KnownVms = ["arc", "uksf-games"];

    private const int UserHz = 100;
    private const long PageBytes = 4096;

    private Dictionary<string, (IReadOnlyList<string> Argv, string Cgroup)> _identity = [];
    private DateTime? _bootTime;
    private string _bootId;

    public Dictionary<int, RawProcess> ReadProcesses()
    {
        _bootTime ??= ReadBootTime();
        _bootId ??= HostReader.TryRead(Path.Combine(roots.Proc, "sys/kernel/random/boot_id"))?.Trim();
        Dictionary<int, RawProcess> processes = [];
        Dictionary<string, (IReadOnlyList<string>, string)> identity = [];
        foreach (var directory in Directory.EnumerateDirectories(roots.Proc))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid) || ParseStat(HostReader.TryRead(Path.Combine(directory, "stat"))) is not { } stat)
            {
                continue;
            }

            var started = _bootTime.Value.AddTicks(stat.StartTicks * (TimeSpan.TicksPerSecond / UserHz));
            var key = $"{pid}:{started.Ticks}";
            if (!_identity.TryGetValue(key, out var known))
            {
                var argv = (HostReader.TryRead(Path.Combine(directory, "cmdline")) ?? "").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var cgroup = (HostReader.TryRead(Path.Combine(directory, "cgroup")) ?? "").Split('\n').FirstOrDefault(line => line.StartsWith("0::"))?[3..]
                                                                                          .Trim() ??
                             "";
                known = (argv, cgroup);
            }

            identity[key] = known;
            processes[pid] = new RawProcess(
                pid,
                stat.Comm,
                stat.State,
                stat.CpuTicks,
                started,
                stat.RssPages * PageBytes,
                known.Argv,
                known.Cgroup,
                ReadThreads(directory),
                _bootId,
                stat.StartTicks
            );
        }

        _identity = identity;
        return processes;
    }

    public List<RawGroup> ReadGroups(IReadOnlyDictionary<int, RawProcess> processes)
    {
        List<RawGroup> groups = Services.Select(service => ReadGroup(service.Name, GroupKinds.Service, service.Path, null, null)).ToList();
        var machineSlice = Path.Combine(roots.Cgroup, "machine.slice");
        List<string> seen = [];
        if (Directory.Exists(machineSlice))
        {
            foreach (var scope in Directory.EnumerateDirectories(machineSlice, "machine-qemu*.scope"))
            {
                var scopeName = Path.GetFileName(scope);
                var name = VmName(scopeName);
                var qemu = QemuProcess(processes.Values, scopeName);
                var (vcpus, memory) = qemu is null ? (null, null) : QemuAllocation(qemu.Argv);
                groups.Add(ReadGroup(name, GroupKinds.Vm, $"machine.slice/{scopeName}", vcpus, memory));
                seen.Add(name);
            }
        }

        groups.AddRange(KnownVms.Except(seen).Select(name => new RawGroup(name, GroupKinds.Vm, null, null, null, null, null, null, null, null, true)));
        return groups;
    }

    public static RawProcess QemuProcess(IEnumerable<RawProcess> processes, string scopeName) =>
        processes.FirstOrDefault(process => process.Cgroup.StartsWith($"/machine.slice/{scopeName}/") &&
                                            process.Argv.Count > 0 &&
                                            Path.GetFileName(process.Argv[0]).StartsWith("qemu", StringComparison.Ordinal)
        );

    public static string VmName(string scopeName)
    {
        var decoded = scopeName.Replace("machine-qemu", "").Replace(".scope", "").Replace(@"\x2d", "-").TrimStart('-');
        var dash = decoded.IndexOf('-');
        return dash > 0 && decoded[..dash].All(char.IsDigit) ? decoded[(dash + 1)..] : decoded;
    }

    public static (int? Vcpus, long? MemoryBytes) QemuAllocation(IReadOnlyList<string> argv)
    {
        int? vcpus = null;
        long? memory = null;
        for (var index = 0; index < argv.Count - 1; index++)
        {
            var value = argv[index + 1];
            if (argv[index] == "-smp" && int.TryParse(value.Split(',')[0], out var count))
            {
                vcpus = count;
            }
            else if (argv[index] == "-m")
            {
                var size = value.Split(',').Select(part => part.StartsWith("size=") ? part[5..] : part).First();
                if (size.EndsWith('k') && long.TryParse(size[..^1], out var kib))
                {
                    memory = kib * 1024;
                }
                else if (size.EndsWith('M') && long.TryParse(size[..^1], out var mib))
                {
                    memory = mib * 1024 * 1024;
                }
            }
        }

        return (vcpus, memory);
    }

    private RawGroup ReadGroup(string name, string kind, string path, int? vcpus, long? memoryAllocated)
    {
        var directory = Path.Combine(roots.Cgroup, path);
        if (!Directory.Exists(directory))
        {
            return new RawGroup(name, kind, path, null, null, null, null, null, vcpus, memoryAllocated, kind == GroupKinds.Vm);
        }

        var usage = HostReader.TryRead(Path.Combine(directory, "cpu.stat"))?.Split('\n').FirstOrDefault(line => line.StartsWith("usage_usec "));
        long? read = null;
        long? write = null;
        foreach (var part in (HostReader.TryRead(Path.Combine(directory, "io.stat")) ?? "").Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("rbytes="))
            {
                read = (read ?? 0) + long.Parse(part[7..]);
            }
            else if (part.StartsWith("wbytes="))
            {
                write = (write ?? 0) + long.Parse(part[7..]);
            }
        }

        return new RawGroup(
            name,
            kind,
            path,
            usage is null ? null : long.Parse(usage[11..]),
            MemoryWithoutCache(HostReader.TryRead(Path.Combine(directory, "memory.current")), HostReader.TryRead(Path.Combine(directory, "memory.stat"))),
            read ?? 0,
            write ?? 0,
            (int?)ParseLong(HostReader.TryRead(Path.Combine(directory, "pids.current"))),
            vcpus,
            memoryAllocated,
            false
        );
    }

    public static long? MemoryWithoutCache(string current, string stat)
    {
        var file = stat?.Split('\n').FirstOrDefault(line => line.StartsWith("file "));
        return ParseLong(current) - (file is null ? 0 : long.Parse(file[5..]));
    }

    private static long? ParseLong(string text) => long.TryParse(text?.Trim(), out var value) ? value : null;

    private static List<RawThread> ReadThreads(string processDirectory)
    {
        List<RawThread> threads = [];
        var tasks = Path.Combine(processDirectory, "task");
        try
        {
            foreach (var task in Directory.EnumerateDirectories(tasks))
            {
                if (int.TryParse(Path.GetFileName(task), out var tid) && ParseStat(HostReader.TryRead(Path.Combine(task, "stat"))) is { } stat)
                {
                    threads.Add(new RawThread(tid, stat.Comm, stat.State, stat.CpuTicks));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

        return threads;
    }

    internal record Stat(string Comm, char State, long CpuTicks, long StartTicks, long RssPages);

    internal static Stat ParseStat(string stat)
    {
        if (string.IsNullOrEmpty(stat))
        {
            return null;
        }

        var open = stat.IndexOf('(');
        var close = stat.LastIndexOf(')');
        if (open < 0 || close < open || close + 2 >= stat.Length)
        {
            return null;
        }

        var fields = stat[(close + 2)..].Split(' ');
        if (fields.Length < 22)
        {
            return null;
        }

        return new Stat(stat[(open + 1)..close], fields[0][0], long.Parse(fields[11]) + long.Parse(fields[12]), long.Parse(fields[19]), long.Parse(fields[21]));
    }

    private DateTime ReadBootTime()
    {
        var line = File.ReadLines(Path.Combine(roots.Proc, "stat")).First(row => row.StartsWith("btime "));
        return DateTime.UnixEpoch.AddSeconds(long.Parse(line.Split(' ')[1]));
    }
}
