using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using FluentAssertions;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

internal static class TelemetryLinuxProbe
{
    public static string Setsid(string childDir, IReadOnlyDictionary<string, string> environment)
    {
        var output = Path.Combine(childDir, "setsid.txt");
        var script = Script(childDir, output);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var info = LinuxProcesses.SetsidStartInfo(script, $"-profiles=\"{childDir}\"", ProcessPriorityClass.Normal, DateTime.UnixEpoch, environment);
        using var process = Process.Start(info);
        process.Should().NotBeNull();
        process!.WaitForExit(5000).Should().BeTrue();
        process.ExitCode.Should().Be(0);
        return File.ReadAllText(output).Trim();
    }

    public static string Unit(string childDir, IReadOnlyDictionary<string, string> environment)
    {
        var output = Path.Combine(childDir, "unit.txt");
        var script = Script(childDir, output);
        var spec = LinuxProcesses.UnitSpec(childDir, Path.Combine(childDir, "unit.rpt"), "/bin/sh", [script], ProcessPriorityClass.Normal, environment);
        var parts = spec.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var command = parts.Skip(2).ToList();
        command[0].Should().Be("env");
        var start = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = parts[0],
            UseShellExecute = false,
            RedirectStandardError = true
        };
        foreach (var argument in command.Skip(1)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        process.Should().NotBeNull();
        process!.WaitForExit(5000).Should().BeTrue();
        process.ExitCode.Should().Be(0);
        return File.ReadAllText(output).Trim();
    }

    private static string Script(string childDir, string output)
    {
        var script = Path.Combine(childDir, "probe.sh");
        File.WriteAllText(script, "#!/bin/sh\nprintf %s \"$UKSF_TELEMETRY_DIR\" > '" + output + "'\n");
        return script;
    }
}

internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Linux child probe";
    }
}
