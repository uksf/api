using System.Diagnostics;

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

    public bool Available => Directory.Exists(specDirectory);

    public string NewUnit(DateTime now) =>
        Available
            ? Template + LinuxProcesses.UnitInstance(now, Guid.NewGuid()) + Suffix
            : throw new InvalidOperationException($"Synthetic launches need the {Template} unit template, but {specDirectory} does not exist");

    public int Launch(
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
        var processId = int.Parse(systemctl(["show", "-P", "MainPID", unit]));
        return processId > 0 ? processId : throw new InvalidOperationException($"{unit} started but has no main process");
    }

    public LaunchUnitState Query(string unit)
    {
        string output;
        try
        {
            output = systemctl(["show", "-p", "LoadState,ActiveState,Job", unit]);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or IOException)
        {
            return LaunchUnitState.Unknown;
        }

        var properties = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                               .Select(line => line.Split('=', 2))
                               .Where(pair => pair.Length == 2)
                               .ToDictionary(pair => pair[0], pair => pair[1]);
        if (!properties.TryGetValue("LoadState", out var load) ||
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

    public void Stop(string unit) => systemctl(["stop", "--no-block", unit]);

    public IReadOnlyList<string> RunningContaining(IReadOnlyList<string> markers)
    {
        if (!Available)
        {
            return [];
        }

        var units = systemctl(["list-units", Template + "*", "--plain", "--no-legend", "--no-pager"])
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(line => line.Split(' ', 2)[0])
                    .Where(unit => unit.StartsWith(Template, StringComparison.Ordinal) && unit.EndsWith(Suffix, StringComparison.Ordinal));
        return units.Where(unit => SpecNames(unit, markers)).ToList();
    }

    private bool SpecNames(string unit, IReadOnlyList<string> markers)
    {
        try
        {
            var spec = File.ReadAllText(SpecPath(unit));
            return markers.Any(marker => spec.Contains(marker, StringComparison.Ordinal));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private string SpecPath(string unit) => Path.Combine(specDirectory, unit[Template.Length..^Suffix.Length]);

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
