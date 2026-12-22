using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
        ErrorsLogged().Should().Equal($"Stopped {unit} because its process id could not be read");
    }

    [Fact]
    public void PidLookupFailure_LogsOnlyTheFailedStop()
    {
        _systemctl.MainPidFails = true;
        _systemctl.StopFails = true;

        var act = () => Start();

        act.Should().Throw<InvalidOperationException>().WithMessage("*systemctl show*failed*");
        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        ErrorsLogged().Should().Equal($"Could not stop {unit} after its process id could not be read");
    }

    [Fact]
    public void PidLookupFailure_LeavesAUnitTheCallerNamed()
    {
        const string CallerUnit = "uksf-arma@caller.service";
        _systemctl.MainPidFails = true;

        var act = () => Start(CallerUnit);

        act.Should().Throw<InvalidOperationException>().WithMessage("*systemctl show*failed*");
        _systemctl.Started.Should().Equal(CallerUnit);
        _systemctl.Stops.Should().BeEmpty();
    }

    private void Start(string unit = null) =>
        _spool.Service.Begin("srv", Executable).Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, "dedi", unit);

    private IEnumerable<string> ErrorsLogged() =>
        _spool.Logger.Invocations.Where(x => x.Method.Name == nameof(IUksfLogger.LogError)).Select(x => (string)x.Arguments[0]);

    private string Executable => Path.Combine(_spool.Home, "arma3server_x64");
}
