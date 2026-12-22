using System;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryOrphanedUnitTests : IDisposable
{
    private readonly FakeSystemctl _systemctl = new();
    private readonly TelemetrySpool _spool = new();
    private readonly Mock<IProcessUtilities> _processes = new();

    public TelemetryOrphanedUnitTests()
    {
        TestProcess.Sight();
        _processes.Setup(x => x.Units).Returns(_systemctl.Units);
    }

    public void Dispose()
    {
        _systemctl.Dispose();
        _spool.Dispose();
    }

    [Fact]
    public void PidLookupFailure_StopsTheUnitThisLaunchNamed()
    {
        _systemctl.MainPidFails = true;

        var act = () => Start();

        act.Should().Throw<InvalidOperationException>().WithMessage("*systemctl show*failed*");
        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        _systemctl.Stops.Should().Contain(unit);
        _spool.Logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains(unit)), It.IsAny<Exception>()), Times.Once);
    }

    private void Start() => _spool.Service.Begin("srv", Executable).Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, "dedi");

    private string Executable => Path.Combine(_spool.Home, "arma3server_x64");
}
