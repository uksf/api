using System;
using System.Diagnostics;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class OwnedProcessSignalTests : IDisposable
{
    private readonly Process _parent;
    private readonly Process _child;

    public OwnedProcessSignalTests()
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(
                "powershell",
                "-NoProfile -Command \"$c = Start-Process ping -ArgumentList '-n','60','127.0.0.1' -PassThru -WindowStyle Hidden; Write-Output $c.Id; Wait-Process -Id $c.Id\""
            )
            : new ProcessStartInfo("sh", "-c \"sleep 60 & echo $!; wait\"");
        start.RedirectStandardOutput = true;
        start.UseShellExecute = false;
        _parent = Process.Start(start)!;
        _child = Process.GetProcessById(int.Parse(_parent.StandardOutput.ReadLine()!.Trim()));
    }

    [Fact]
    public void KillOwned_SignalsTheConfirmedProcessAndLeavesItsUnconfirmedChildRunning()
    {
        var signalled = new ProcessUtilities().KillOwned(OwnedProcesses.Track(_parent.Id));

        signalled.Should().NotBeNull();
        _parent.WaitForExit(TimeSpan.FromSeconds(10)).Should().BeTrue();
        _child.Refresh();
        _child.HasExited.Should().BeFalse();
    }

    public void Dispose()
    {
        foreach (var process in new[] { _child, _parent })
        {
            if (!process.HasExited) process.Kill();
            process.Dispose();
        }
    }
}
