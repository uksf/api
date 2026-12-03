namespace UKSF.Api.Core.Processes;

public static class LinuxProcessStartTime
{
    private const int UserHz = 100;
    private const int StartTimeFieldAfterCommand = 19;

    public static DateTime? Read(int processId, string procRoot = "/proc")
    {
        try
        {
            var stat = File.ReadAllText(Path.Combine(procRoot, processId.ToString(), "stat"));
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            var startTicks = long.Parse(fields[StartTimeFieldAfterCommand]);
            var bootSeconds = File.ReadLines(Path.Combine(procRoot, "stat")).First(line => line.StartsWith("btime ")).Split(' ')[1];
            return DateTime.UnixEpoch.AddSeconds(long.Parse(bootSeconds)).AddTicks(startTicks * (TimeSpan.TicksPerSecond / UserHz));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException
                                              or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }
}
