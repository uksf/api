using System.Diagnostics;
using FluentAssertions;

namespace UKSF.Api.ArmaServer.Tests.Services;

internal sealed class HostLockHolder(Process process)
{
    public static HostLockHolder Hold(string path)
    {
        var process = Process.Start(Flock(["-x", path, "-c", "echo held; exec sleep 30"]))!;
        process.StandardOutput.ReadLine().Should().Be("held");
        return new HostLockHolder(process);
    }

    public static int TryOnce(string path)
    {
        using var process = Process.Start(Flock(["-n", path, "true"]))!;
        process.WaitForExit();
        return process.ExitCode;
    }

    public void Release()
    {
        process.Kill(true);
        process.WaitForExit();
        process.Dispose();
    }

    private static ProcessStartInfo Flock(string[] arguments)
    {
        var startInfo = new ProcessStartInfo("flock") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        return startInfo;
    }
}
