using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Management;

namespace UKSF.Api.Core.Processes;

public record ProcessCommandLineInfo(int ProcessId, string CommandLine);

public interface IProcessUtilities
{
    int LaunchManagedProcess(string executable, string arguments, ProcessPriorityClass priority, IReadOnlyDictionary<string, string> environment = null);
    void KillProcess(Process process, bool entireProcessTree = true);
    Process FindProcessById(int id);
    Process FindProcessByName(string name);
    Process[] GetProcessesByName(string name);
    Process[] GetProcesses();
    IReadOnlyList<ProcessCommandLineInfo> GetProcessesWithCommandLine(string processNamePrefix);
    bool IsProcessAlive(int pid);
}

[ExcludeFromCodeCoverage]
public class ProcessUtilities : IProcessUtilities
{
    public int LaunchManagedProcess(string executable, string arguments, ProcessPriorityClass priority, IReadOnlyDictionary<string, string> environment = null)
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxProcesses.LaunchDetached(executable, arguments, priority, DateTime.Now, environment);
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Managed processes need Windows or Linux");
        }

        var processId = 0;
        using ManagementClass managementClass = new("Win32_Process");
        ManagementClass processInfo = new("Win32_ProcessStartup");
        processInfo.Properties["CreateFlags"].Value = 0x00000008;
        processInfo.Properties["PriorityClass"].Value = (uint)priority;
        if (environment is { Count: > 0 })
        {
            processInfo.Properties["EnvironmentVariables"].Value = MergedEnvironment(environment);
        }

        var inParameters = managementClass.GetMethodParameters("Create");
        inParameters["CommandLine"] = $"\"{executable}\" {arguments}";
        inParameters["ProcessStartupInformation"] = processInfo;

        var result = managementClass.InvokeMethod("Create", inParameters, null);
        if (result is not null && (uint)result.Properties["ReturnValue"].Value == 0)
        {
            processId = Convert.ToInt32(result.Properties["ProcessId"].Value.ToString());
        }

        return processId;
    }

    private static string[] MergedEnvironment(IReadOnlyDictionary<string, string> extra)
    {
        var skip = new HashSet<string>(extra.Keys, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        List<string> values = [];
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = (string)entry.Key;
            if (skip.Contains(key)) continue;
            values.Add(key + "=" + entry.Value);
        }

        foreach (var pair in extra) values.Add(pair.Key + "=" + pair.Value);
        return values.ToArray();
    }

    public void KillProcess(Process process, bool entireProcessTree = true)
    {
        process.Kill(entireProcessTree);
    }

    public Process FindProcessById(int id)
    {
        return Process.GetProcesses().FirstOrDefault(x => x.Id == id);
    }

    public Process FindProcessByName(string name)
    {
        return Process.GetProcesses().FirstOrDefault(x => x.ProcessName == name);
    }

    public Process[] GetProcessesByName(string name)
    {
        return Process.GetProcessesByName(name);
    }

    public Process[] GetProcesses()
    {
        return Process.GetProcesses();
    }

    public bool IsProcessAlive(int pid)
    {
        try
        {
            var process = Process.GetProcessById(pid);
            return process is { HasExited: false };
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public IReadOnlyList<ProcessCommandLineInfo> GetProcessesWithCommandLine(string processNamePrefix)
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxProcesses.GetProcessesWithCommandLine(processNamePrefix);
        }

        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var query = $"SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name LIKE '{processNamePrefix}%'";
        using ManagementObjectSearcher searcher = new(query);
        List<ProcessCommandLineInfo> results = [];
        foreach (var obj in searcher.Get())
        {
            var pid = Convert.ToInt32(obj["ProcessId"]);
            var cmdLine = obj["CommandLine"]?.ToString() ?? "";
            results.Add(new ProcessCommandLineInfo(pid, cmdLine));
        }

        return results;
    }
}
