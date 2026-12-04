namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class ResourceSample
{
    public DateTime At { get; set; }
    public int Interval { get; set; }
    public HostSample Host { get; set; } = new();
    public List<GroupSample> Groups { get; set; } = [];
    public List<ArmaSample> Arma { get; set; } = [];
    public List<ProcessSample> Processes { get; set; } = [];
    public int? CollectorMs { get; set; }
    public List<ActiveAlert> Alerts { get; set; } = [];
}

public class HostSample
{
    public int Cpus { get; set; }
    public int? Cpu { get; set; }
    public List<int?> Cores { get; set; } = [];
    public List<int?> CoreMhz { get; set; } = [];
    public int MemTotalMiB { get; set; }
    public int MemAvailableMiB { get; set; }
    public int SwapTotalMiB { get; set; }
    public int SwapUsedMiB { get; set; }
    public int? PsiCpu { get; set; }
    public int? PsiMemory { get; set; }
    public int? PsiIo { get; set; }
    public int? Tctl { get; set; }
    public List<DiskSample> Disks { get; set; } = [];
    public List<NetSample> Nets { get; set; } = [];
}

public class DiskSample
{
    public string Mount { get; set; }
    public int? TotalMiB { get; set; }
    public int? FreeMiB { get; set; }
    public int? ReadKiBs { get; set; }
    public int? WriteKiBs { get; set; }
    public int? Temp { get; set; }
}

public class NetSample
{
    public string Name { get; set; }
    public int? RxKiBs { get; set; }
    public int? TxKiBs { get; set; }
}

public static class GroupKinds
{
    public const string Service = "service";
    public const string Vm = "vm";
    public const string Other = "other";
}

public class GroupSample
{
    public string Name { get; set; }
    public string Kind { get; set; }
    public int? Cpu { get; set; }
    public int? MemMiB { get; set; }
    public int? ReadKiBs { get; set; }
    public int? WriteKiBs { get; set; }
    public int? Tasks { get; set; }
    public int? VcpuAllocated { get; set; }
    public int? MemAllocatedMiB { get; set; }
    public bool Stopped { get; set; }
}

public static class ArmaRoles
{
    public const string Server = "server";
    public const string HeadlessClient = "hc";
}

public class ArmaSample
{
    public string Series { get; set; }
    public string Label { get; set; }
    public string Run { get; set; }
    public bool Managed { get; set; }
    public string Role { get; set; }
    public int Pid { get; set; }
    public DateTime Started { get; set; }
    public int? Cpu { get; set; }
    public int RssMiB { get; set; }
    public int? MainThread { get; set; }
    public int? BusiestOther { get; set; }
    public string BusiestOtherName { get; set; }
    public int? Players { get; set; }
    public string State { get; set; }
}

public class ProcessSample
{
    public int Pid { get; set; }
    public string Name { get; set; }
    public int? Cpu { get; set; }
    public int RssMiB { get; set; }
    public char State { get; set; }
    public string Blocked { get; set; }
    public string Group { get; set; }
}

public static class AlertLevels
{
    public const string Amber = "amber";
    public const string Red = "red";

    public static int Rank(string level) =>
        level == Red   ? 2 :
        level == Amber ? 1 : 0;
}

public class ActiveAlert
{
    public string Rule { get; set; }
    public string Target { get; set; }
    public string Level { get; set; }
    public string Detail { get; set; }
}
