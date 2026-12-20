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
    public void LaunchUnits_Available_IsFalseInVerifyModeEvenWhenSpecDirectoryExists()
    {
        var verifyUnits = new LaunchUnits(_systemctl.Run, _systemctl.SpecDirectory, () => true);
        var productionUnits = new LaunchUnits(_systemctl.Run, _systemctl.SpecDirectory, () => false);

        verifyUnits.Available.Should().BeFalse();
        productionUnits.Available.Should().BeTrue();
    }

    [Fact]
    public void ProductionMode_LaunchesAUnit()
    {
        var pid = LinuxProcesses.LaunchDetached(Executable, "-port=2302", ProcessPriorityClass.Normal, Now, null, _systemctl.Units, false);

        pid.Should().Be(_systemctl.MainPid);
        _systemctl.Started.Should().ContainSingle().Which.Should().StartWith("uksf-arma@");
    }

    [Fact]
    public void VerifyMode_LaunchesAPlainChildAndCreatesNoUnit()
    {
        Exception thrown = null;
        var pid = 0;
        try
        {
            pid = LinuxProcesses.LaunchDetached(Executable, "-port=2302", ProcessPriorityClass.Normal, Now, null, _systemctl.Units, true);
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
        }
    }
}
