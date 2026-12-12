namespace UKSF.Api.Core.Processes;

public enum ProcRead
{
    Missing,
    Failed,
    Ok
}

public readonly record struct LinuxIncarnation(string BootId, long StartTicks, DateTime? WallTime);

public readonly record struct LinuxProcessProbe(ProcRead Kind, LinuxIncarnation? Identity)
{
    public static LinuxProcessProbe Missing() => new(ProcRead.Missing, null);

    public static LinuxProcessProbe Failed() => new(ProcRead.Failed, null);

    public static LinuxProcessProbe Found(LinuxIncarnation identity) => new(ProcRead.Ok, identity);
}

public static class LinuxProcessStartTime
{
    private const int UserHz = 100;
    private const int StartTimeFieldAfterCommand = 19;

    public static DateTime? Read(int processId, string procRoot = "/proc")
    {
        try
        {
            var startTicks = StartTicks(File.ReadAllText(Path.Combine(procRoot, processId.ToString(), "stat")));
            var bootSeconds = File.ReadLines(Path.Combine(procRoot, "stat")).First(line => line.StartsWith("btime ")).Split(' ')[1];
            return DateTime.UnixEpoch.AddSeconds(long.Parse(bootSeconds)).AddTicks(startTicks * (TimeSpan.TicksPerSecond / UserHz));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException
                                              or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    public static LinuxProcessProbe Probe(int processId, string procRoot = "/proc")
    {
        if (processId <= 0)
        {
            return LinuxProcessProbe.Failed();
        }

        if (IsLiveProc(procRoot))
        {
            var presence = LinuxProcessPresence.Probe(processId);
            if (presence == ProcRead.Missing)
            {
                return LinuxProcessProbe.Missing();
            }

            if (presence != ProcRead.Ok)
            {
                return LinuxProcessProbe.Failed();
            }
        }

        return ReadIdentity(processId, procRoot);
    }

    public static bool SameIncarnation(string bootId, long? startTicks, LinuxIncarnation? observed) =>
        observed is { } live && startTicks == live.StartTicks && (string.IsNullOrEmpty(bootId) || bootId == live.BootId);

    private static LinuxProcessProbe ReadIdentity(int processId, string procRoot)
    {
        try
        {
            var stat = File.ReadAllText(Path.Combine(procRoot, processId.ToString(), "stat"));
            var startTicks = StartTicks(stat);
            var bootId = ReadBootId(procRoot);
            if (string.IsNullOrEmpty(bootId))
            {
                return LinuxProcessProbe.Failed();
            }

            return LinuxProcessProbe.Found(new LinuxIncarnation(bootId, startTicks, Read(processId, procRoot)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException
                                              or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return LinuxProcessProbe.Failed();
        }
    }

    private static long StartTicks(string stat)
    {
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return long.Parse(fields[StartTimeFieldAfterCommand]);
    }

    private static string ReadBootId(string procRoot)
    {
        var path = Path.Combine(procRoot, "sys", "kernel", "random", "boot_id");
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    private static bool IsLiveProc(string procRoot)
    {
        try
        {
            return string.Equals(Path.GetFullPath(procRoot), Path.GetFullPath("/proc"), StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
