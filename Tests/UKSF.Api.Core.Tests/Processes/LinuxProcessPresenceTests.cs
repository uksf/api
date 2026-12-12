using System;
using System.Diagnostics;
using FluentAssertions;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public class LinuxProcessPresenceTests
{
    [Fact]
    public void Classify_OnlyEsrchIsMissing_AndEpermStillExists()
    {
        LinuxProcessPresence.Classify(0, LinuxProcessPresence.Esrch).Should().Be(ProcRead.Ok);
        LinuxProcessPresence.Classify(-1, LinuxProcessPresence.Esrch).Should().Be(ProcRead.Missing);
        LinuxProcessPresence.Classify(-1, LinuxProcessPresence.Eperm).Should().Be(ProcRead.Ok);
        LinuxProcessPresence.Classify(-1, 5).Should().Be(ProcRead.Failed);
    }

    [Fact]
    public void Probe_ReapedChildIsMissing_AndRunningChildExists()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("sleep", "30") { UseShellExecute = false });
        var pid = process!.Id;
        try
        {
            LinuxProcessPresence.Probe(pid).Should().Be(ProcRead.Ok);
            LinuxProcessStartTime.Probe(pid).Kind.Should().Be(ProcRead.Ok);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            process.WaitForExit();
        }

        LinuxProcessPresence.Probe(pid).Should().Be(ProcRead.Missing);
        LinuxProcessStartTime.Probe(pid).Kind.Should().Be(ProcRead.Missing);
    }
}
