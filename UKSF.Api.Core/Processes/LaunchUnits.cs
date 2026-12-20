using System.Diagnostics;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Core.Processes;

public enum LaunchUnitState
{
    Gone,
    Running,
    Unknown
}

public sealed class LaunchUnits(Func<IReadOnlyList<string>, string> systemctl, string specDirectory)
{
    private const string Template = "uksf-arma@";
    private const string Suffix = ".service";

    public static LaunchUnits System { get; } = new(RunSystemctl, "/run/uksf-arma");

    public static LaunchUnits ForHost() => ForHost(OperatingSystem.IsLinux(), VerifyMode.FromEnvironment().Enabled, System);

    internal static LaunchUnits ForHost(bool isLinux, bool verifyMode, LaunchUnits system) => isLinux && !verifyMode ? system : null;

    public bool Available => Directory.Exists(specDirectory);

    public static string NewUnit(DateTime now) => Named(LinuxProcesses.UnitInstance(now, Guid.NewGuid()));

    public static string Named(string instance) => Template + instance + Suffix;

    public static string InstanceOf(string unit) => unit[Template.Length..^Suffix.Length];

    public int Launch(
        string unit,
        string executable,
        string arguments,
        ProcessPriorityClass priority,
        DateTime now,
        IReadOnlyDictionary<string, string> environment = null
    )
    {
        Start(unit, executable, arguments, priority, now, environment);
        return MainProcessId(unit);
    }

    public void Start(
        string unit,
        string executable,
        string arguments,
        ProcessPriorityClass priority,
        DateTime now,
        IReadOnlyDictionary<string, string> environment = null
    )
    {
        var workingDirectory = Path.GetDirectoryName(executable) ?? "/";
        var argv = LinuxProcesses.SplitArguments(arguments);
        var logPath = LinuxProcesses.LogPath(executable, argv, now);
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllText(SpecPath(unit), LinuxProcesses.UnitSpec(workingDirectory, logPath, executable, argv, priority, environment));
        systemctl(["start", unit]);
    }

    public int MainProcessId(string unit)
    {
        var processId = int.Parse(systemctl(["show", "-P", "MainPID", unit]));
        return processId > 0 ? processId : throw new InvalidOperationException($"{unit} started but has no main process");
    }

    public LaunchUnitState Query(string unit)
    {
        var properties = Properties(unit);
        if (properties is null ||
            !properties.TryGetValue("LoadState", out var load) ||
            !properties.TryGetValue("ActiveState", out var active) ||
            !properties.TryGetValue("Job", out var job) ||
            load.Length == 0)
        {
            return LaunchUnitState.Unknown;
        }

        if (job.Length > 0)
        {
            return LaunchUnitState.Running;
        }

        return active switch
        {
            "inactive" or "failed"                                                    => LaunchUnitState.Gone,
            "active" or "activating" or "deactivating" or "reloading" or "refreshing" => LaunchUnitState.Running,
            _                                                                         => LaunchUnitState.Unknown
        };
    }

    public bool IsActive(string unit) =>
        Properties(unit) is { } properties &&
        properties.GetValueOrDefault("ActiveState") == "active" &&
        properties.TryGetValue("Job", out var job) &&
        job.Length == 0;

    public void Stop(string unit) => systemctl(["stop", "--no-block", unit]);

    public IReadOnlyList<string> List(string instancePattern) =>
        systemctl(["list-units", "--all", "--plain", "--no-legend", "--no-pager", Named(instancePattern)])
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', 2)[0])
            .ToList();

    private Dictionary<string, string> Properties(string unit)
    {
        try
        {
            return systemctl(["show", "-p", "LoadState,ActiveState,Job", unit])
                   .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                   .Select(line => line.Split('=', 2))
                   .Where(pair => pair.Length == 2)
                   .ToDictionary(pair => pair[0], pair => pair[1]);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or IOException)
        {
            return null;
        }
    }

    private string SpecPath(string unit) => Path.Combine(specDirectory, InstanceOf(unit));

    private static string RunSystemctl(IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo("systemctl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            throw new TimeoutException($"systemctl {string.Join(' ', arguments)} did not finish in 30 seconds");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"systemctl {string.Join(' ', arguments)} failed: {error.Result.Trim()}");
        }

        return output.Result.Trim();
    }
}
