using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

internal static class TelemetryRound3Support
{
    public static string WindowsChild(string childDir, IReadOnlyDictionary<string, string> environment)
    {
        var output = Path.Combine(childDir, "wmi.txt");
        var pid = new ProcessUtilities().LaunchManagedProcess("cmd.exe", $"/c set UKSF_TELEMETRY_DIR> \"{output}\"", ProcessPriorityClass.Normal, environment);
        Wait(pid, output);
        return ReadValue(output);
    }

    public static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /D \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            process.WaitForExit();
            if (process.ExitCode == 0) return;
            using var junction = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            junction.WaitForExit();
            if (junction.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd() + junction.StandardError.ReadToEnd());
            return;
        }

        Directory.CreateSymbolicLink(link, target);
    }

    private static void Wait(int pid, string output)
    {
        try
        {
            Process.GetProcessById(pid).WaitForExit(5000);
        }
        catch (ArgumentException) { }

        for (var attempt = 0; attempt < 20 && !File.Exists(output); attempt++) Thread.Sleep(50);
    }

    private static string ReadValue(string output)
    {
        var line = File.ReadAllText(output).Trim();
        line.Should().StartWith("UKSF_TELEMETRY_DIR=");
        return line["UKSF_TELEMETRY_DIR=".Length..];
    }
}

internal sealed class LateIndex : ITelemetryIndex
{
    public TelemetryEntry Local { get; init; }
    public TelemetryInsertResult Found { get; init; }
    public bool Inserted { get; private set; }

    public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) => Task.FromResult<TelemetryEntry>(null);

    public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) => Task.FromResult(Local);

    public Task<TelemetryInsertResult> Insert(TelemetryEntry entry)
    {
        Inserted = true;
        return Task.FromResult(Found);
    }

    public Task SaveToken(TelemetryToken token) => Task.CompletedTask;

    public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
}
