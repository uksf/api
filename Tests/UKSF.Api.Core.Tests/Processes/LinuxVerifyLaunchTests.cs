using System;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public class LinuxVerifyLaunchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uksf-verify-launch-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSystemctl _systemctl = new();
    private static readonly DateTime Now = new(2026, 11, 10, 17, 5, 9, 42);

    public LinuxVerifyLaunchTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Executable, OperatingSystem.IsWindows() ? "" : "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public void Dispose()
    {
        _systemctl.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Executable => Path.Combine(_root, "arma3server_x64");

    [Fact]
    public void LaunchUnits_ForHost_ReturnsNullInVerifyModeOrOffLinux()
    {
        LaunchUnits.ForHost(isLinux: true, verifyMode: true, _systemctl.Units).Should().BeNull();
        LaunchUnits.ForHost(isLinux: false, verifyMode: false, _systemctl.Units).Should().BeNull();
        LaunchUnits.ForHost(isLinux: false, verifyMode: true, _systemctl.Units).Should().BeNull();
        LaunchUnits.ForHost(isLinux: true, verifyMode: false, _systemctl.Units).Should().BeSameAs(_systemctl.Units);
    }

    [Fact]
    public void ProductionMode_LaunchesAUnit()
    {
        var units = LaunchUnits.ForHost(isLinux: true, verifyMode: false, _systemctl.Units);
        var pid = LinuxProcesses.LaunchDetached(Executable, "-port=2302", ProcessPriorityClass.Normal, Now, null, units);

        pid.Should().Be(_systemctl.MainPid);
        _systemctl.Started.Should().ContainSingle().Which.Should().StartWith("uksf-arma@");
    }

    [Fact]
    public void VerifyMode_LaunchesAPlainChildAndCreatesNoUnit()
    {
        var units = LaunchUnits.ForHost(isLinux: true, verifyMode: true, _systemctl.Units);
        Exception thrown = null;
        var pid = 0;
        try
        {
            pid = LinuxProcesses.LaunchDetached(Executable, "-port=2302", ProcessPriorityClass.Normal, Now, null, units);
        }
        catch (Exception exception)
        {
            thrown = exception;
        }

        _systemctl.Started.Should().BeEmpty();
        Directory.EnumerateFiles(_systemctl.SpecDirectory).Should().BeEmpty();
        if (OperatingSystem.IsWindows())
        {
            thrown.Should().BeOfType<System.ComponentModel.Win32Exception>();
        }
        else
        {
            thrown.Should().BeNull();
            pid.Should().BeGreaterThan(0);
            WaitForExit(pid);
        }
    }

    private static void WaitForExit(int pid)
    {
        try
        {
            using var child = Process.GetProcessById(pid);
            child.WaitForExit(TimeSpan.FromSeconds(10)).Should().BeTrue($"launched child {pid} should exit before its folder is deleted");
        }
        catch (ArgumentException) { }
    }
}
