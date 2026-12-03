using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UKSF.Api.ArmaServer.ResourceMonitor;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public sealed class FakeHost : IDisposable
{
    public const long BootSeconds = 1796109300;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"fakehost-{Guid.NewGuid():N}");

    public FakeHost()
    {
        Roots = new HostRoots(Path.Combine(_root, "proc"), Path.Combine(_root, "sys"), Path.Combine(_root, "cgroup"));
        Directory.CreateDirectory(Roots.Proc);
    }

    public HostRoots Roots { get; }

    public static DateTime BootTime => DateTime.UnixEpoch.AddSeconds(BootSeconds);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    public void Write(string relativeToRoot, string content)
    {
        var path = Path.Combine(_root, relativeToRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Cpu(long busyPerCore, long idlePerCore, int cores = 2)
    {
        var lines = new List<string> { $"cpu  {busyPerCore * cores} 0 0 {idlePerCore * cores} 0 0 0 0 0 0" };
        lines.AddRange(Enumerable.Range(0, cores).Select(core => $"cpu{core} {busyPerCore} 0 0 {idlePerCore} 0 0 0 0 0 0"));
        lines.Add($"btime {BootSeconds}");
        Write("proc/stat", string.Join('\n', lines) + "\n");
    }

    public void Memory(long totalKb, long availableKb, long swapTotalKb, long swapFreeKb) =>
        Write(
            "proc/meminfo",
            $"MemTotal: {totalKb} kB\nMemFree: 1 kB\nMemAvailable: {availableKb} kB\nSwapTotal: {swapTotalKb} kB\nSwapFree: {swapFreeKb} kB\n"
        );

    public void Process(
        int pid,
        string comm,
        char state,
        long cpuTicks,
        long startTicks,
        long rssPages,
        string[] argv,
        string cgroup,
        params (int Tid, string Comm, char State, long Ticks)[] threads
    )
    {
        Write($"proc/{pid}/stat", Stat(pid, comm, state, cpuTicks, startTicks, rssPages));
        Write($"proc/{pid}/cmdline", string.Join('\0', argv) + "\0");
        Write($"proc/{pid}/cgroup", $"0::{cgroup}\n");
        foreach (var thread in threads.Length == 0 ? [(pid, comm, state, cpuTicks)] : threads)
        {
            Write($"proc/{pid}/task/{thread.Tid}/stat", Stat(thread.Tid, thread.Comm, thread.State, thread.Ticks, startTicks, rssPages));
        }
    }

    public void RemoveProcess(int pid) => Directory.Delete(Path.Combine(Roots.Proc, pid.ToString()), true);

    public static string Stat(int pid, string comm, char state, long cpuTicks, long startTicks, long rssPages)
    {
        var fields = new string[22];
        Array.Fill(fields, "0");
        fields[0] = state.ToString();
        fields[11] = cpuTicks.ToString();
        fields[12] = "0";
        fields[19] = startTicks.ToString();
        fields[21] = rssPages.ToString();
        return $"{pid} ({comm}) {string.Join(' ', fields)}\n";
    }

    public static DateTime Started(long startTicks) => BootTime.AddTicks(startTicks * (TimeSpan.TicksPerSecond / 100));
}
