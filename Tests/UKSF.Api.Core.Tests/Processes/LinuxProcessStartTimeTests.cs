using System;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public class LinuxProcessStartTimeTests : IDisposable
{
    private readonly string _procRoot = Path.Combine(Path.GetTempPath(), $"proc-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_procRoot))
        {
            Directory.Delete(_procRoot, true);
        }
    }

    [Fact]
    public void Read_ReturnsBootTimePlusStartTicks()
    {
        WriteProc(4242, "4242 (rv Main) x) S 1 4242 4242 0 -1 4194560 100 0 0 0 5 6 0 0 15 -5 70 0 16438451 3000000000 50000");

        var startTime = LinuxProcessStartTime.Read(4242, _procRoot);

        startTime.Should().Be(new DateTime(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc).AddSeconds(164384.51));
    }

    [Fact]
    public void Read_ReturnsNullWhenProcessIsGone()
    {
        WriteProc(4242, "4242 (arma) S 1 4242 4242 0 -1 4194560 100 0 0 0 5 6 0 0 15 -5 70 0 16438451 3000000000 50000");

        LinuxProcessStartTime.Read(9999, _procRoot).Should().BeNull();
    }

    [Fact]
    public void Probe_MissingDirectoryWithoutEsrchIsFailed_AndUnreadableStatIsFailed()
    {
        Directory.CreateDirectory(_procRoot);
        LinuxProcessStartTime.Probe(4242, _procRoot).Kind.Should().Be(ProcRead.Failed);

        WriteProc(4242, "not a stat");
        WriteBootId("boot-a");
        LinuxProcessStartTime.Probe(4242, _procRoot).Kind.Should().Be(ProcRead.Failed);
    }

    [Fact]
    public void Probe_SameTicksAcrossBtimeStep_IsTheSameIncarnation()
    {
        const string stat = "4242 (rv Main) x) S 1 4242 4242 0 -1 4194560 100 0 0 0 5 6 0 0 15 -5 70 0 16438451 3000000000 50000";
        WriteProc(4242, stat);
        WriteBootId("boot-a");

        var first = LinuxProcessStartTime.Probe(4242, _procRoot);
        File.WriteAllText(Path.Combine(_procRoot, "stat"), "cpu  1 2 3\nbtime 1796109400\nprocesses 5\n");
        var second = LinuxProcessStartTime.Probe(4242, _procRoot);

        first.Kind.Should().Be(ProcRead.Ok);
        first.Identity!.Value.StartTicks.Should().Be(16438451);
        first.Identity.Value.BootId.Should().Be("boot-a");
        second.Identity!.Value.StartTicks.Should().Be(16438451);
        second.Identity.Value.BootId.Should().Be("boot-a");
        second.Identity.Value.WallTime.Should().NotBe(first.Identity.Value.WallTime);
        LinuxProcessStartTime.SameIncarnation("boot-a", 16438451, second.Identity).Should().BeTrue();
        LinuxProcessStartTime.SameIncarnation("boot-a", 100, second.Identity).Should().BeFalse();
        LinuxProcessStartTime.SameIncarnation("boot-b", 16438451, second.Identity).Should().BeFalse();
    }

    [Fact]
    public void Probe_UnreadableStatFile_IsFailed()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        WriteProc(4242, "4242 (arma) S 1 4242 4242 0 -1 4194560 100 0 0 0 5 6 0 0 15 -5 70 0 16438451 3000000000 50000");
        WriteBootId("boot-a");
        File.SetUnixFileMode(Path.Combine(_procRoot, "4242", "stat"), UnixFileMode.None);

        LinuxProcessStartTime.Probe(4242, _procRoot).Kind.Should().Be(ProcRead.Failed);
    }

    [Fact]
    public void Read_IsIdenticalAcrossReadsAndMatchesDotnetForCurrentProcess()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var current = Process.GetCurrentProcess();
        var first = LinuxProcessStartTime.Read(current.Id);
        var second = LinuxProcessStartTime.Read(current.Id);

        first.Should().NotBeNull();
        second.Should().Be(first);
        first.Value.Should().BeCloseTo(current.StartTime.ToUniversalTime(), TimeSpan.FromSeconds(1));
    }

    private void WriteProc(int processId, string stat)
    {
        Directory.CreateDirectory(Path.Combine(_procRoot, processId.ToString()));
        File.WriteAllText(Path.Combine(_procRoot, processId.ToString(), "stat"), stat + "\n");
        File.WriteAllText(Path.Combine(_procRoot, "stat"), "cpu  1 2 3\nbtime 1796109300\nprocesses 5\n");
    }

    private void WriteBootId(string bootId)
    {
        var directory = Path.Combine(_procRoot, "sys", "kernel", "random");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "boot_id"), bootId + "\n");
    }
}
