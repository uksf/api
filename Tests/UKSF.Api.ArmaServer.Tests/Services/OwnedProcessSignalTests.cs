using System;
using System.ComponentModel;
using System.Diagnostics;
using FluentAssertions;
using Moq;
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
        var signalled = new ProcessUtilities().KillOwned(TestProcess.Of(_parent));

        signalled.Should().NotBeNull();
        _parent.WaitForExit(TimeSpan.FromSeconds(10)).Should().BeTrue();
        _child.Refresh();
        _child.HasExited.Should().BeFalse();
        signalled!.Dispose();
    }

    [Fact]
    public void KillOwned_DisposesProcessWhenSecondProbeFails()
    {
        var tracked = TestProcess.Of(_parent);
        var process = StartExitedProcess();
        process.WaitForExit();
        process.HasExited.Should().BeTrue();
        var probes = 0;
        var previousReader = OwnedProcesses.SightingReader.Value;
        OwnedProcesses.SightingReader.Value = pid =>
        {
            if (pid != tracked.ProcessId) return new ProcessSighting(ProcessSight.Absent);
            return ++probes == 1
                ? new ProcessSighting(ProcessSight.Present, tracked.StartedAt, tracked.BootId, tracked.StartTicks)
                : new ProcessSighting(ProcessSight.Absent);
        };
        try
        {
            var utilities = new Mock<IProcessUtilities>();
            utilities.Setup(x => x.FindProcessById(tracked.ProcessId)).Returns(process);

            var result = utilities.Object.KillOwned(tracked);

            result.Should().BeNull();
            FluentActions.Invoking(() => process.HasExited).Should().Throw<InvalidOperationException>();
            utilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = previousReader;
            process.Dispose();
        }
    }

    [Fact]
    public void KillOwned_DisposesProcessWhenKillThrows()
    {
        var tracked = TestProcess.Of(_parent);
        var process = StartExitedProcess();
        process.WaitForExit();
        process.HasExited.Should().BeTrue();
        var utilities = new Mock<IProcessUtilities>();
        utilities.Setup(x => x.FindProcessById(tracked.ProcessId)).Returns(process);
        utilities.Setup(x => x.KillProcess(process)).Throws(new Win32Exception(5));

        FluentActions.Invoking(() => utilities.Object.KillOwned(tracked)).Should().Throw<Win32Exception>().Which.NativeErrorCode.Should().Be(5);

        FluentActions.Invoking(() => process.HasExited).Should().Throw<InvalidOperationException>();
    }

    private static Process StartExitedProcess()
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", "/c exit 0") : new ProcessStartInfo("sh", "-c \"exit 0\"");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        return Process.Start(start)!;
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
