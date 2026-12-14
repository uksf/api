using System;
using System.IO;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class ArmaSyntheticLaunchGateTests : IDisposable
{
    private const string OtherMain = "uksf-arma@synthetic-development-main.service";
    private readonly FakeSystemctl _systemctl = new();
    private readonly TempDirectory _temp = new("uksf-synthetic-gate");
    private int _launches;

    public void Dispose()
    {
        _systemctl.Dispose();
        _temp.Dispose();
    }

    private ArmaSyntheticLaunchGate Gate(LaunchUnits units, bool open = true)
    {
        var gate = new ArmaSyntheticLaunchGate(
            units,
            "Production",
            _temp.Combine("synthetic.lock"),
            TimeSpan.FromMilliseconds(100),
            new Mock<IUksfLogger>().Object
        );
        if (open) gate.Open();
        return gate;
    }

    private SyntheticAdmission Acquire(ArmaSyntheticLaunchGate gate, string runId) => gate.TryAcquire(runId, () => _launches++);

    [Fact]
    public void AGateThatWasNeverOpened_RefusesWithoutLaunching()
    {
        Acquire(Gate(_systemctl.Units, false), "run-A").Should().Be(SyntheticAdmission.Unavailable);

        _launches.Should().Be(0);
    }

    [Fact]
    public void WithoutUnits_AdmitsOneRunAtATimeUntilItIsReleased()
    {
        var gate = Gate(null);

        Acquire(gate, "run-A").Should().Be(SyntheticAdmission.Acquired);
        Acquire(gate, "run-B").Should().Be(SyntheticAdmission.Busy);
        gate.CurrentRunId.Should().Be("run-A");
        gate.Release("run-B");
        gate.CurrentRunId.Should().Be("run-A");
        gate.Release("run-A");

        Acquire(gate, "run-B").Should().Be(SyntheticAdmission.Acquired);
        _launches.Should().Be(2);
    }

    [Theory]
    [InlineData(FakeUnitState.Queued, SyntheticAdmission.Busy)]
    [InlineData(FakeUnitState.Activating, SyntheticAdmission.Busy)]
    [InlineData(FakeUnitState.Active, SyntheticAdmission.Busy)]
    [InlineData(FakeUnitState.Inactive, SyntheticAdmission.Acquired)]
    [InlineData(FakeUnitState.Failed, SyntheticAdmission.Acquired)]
    [InlineData(FakeUnitState.QueryError, SyntheticAdmission.Unavailable)]
    public void ASyntheticUnitAnywhereOnTheHost_DecidesAdmissionByItsStateAndJob(FakeUnitState state, SyntheticAdmission expected)
    {
        _systemctl.Set(OtherMain, state);

        Acquire(Gate(_systemctl.Units), "run-A").Should().Be(expected);

        _launches.Should().Be(expected == SyntheticAdmission.Acquired ? 1 : 0);
    }

    [Fact]
    public void AUnitListThatCannotBeRead_RefusesWithoutLaunching()
    {
        _systemctl.ListFails = true;

        Acquire(Gate(_systemctl.Units), "run-A").Should().Be(SyntheticAdmission.Unavailable);

        _launches.Should().Be(0);
    }

    [Fact]
    public void WithoutTheUnitTemplate_RefusesWithoutCallingSystemctl()
    {
        var units = new LaunchUnits(_ => throw new InvalidOperationException("must not run"), Path.Combine(_temp, "missing"));

        Acquire(Gate(units), "run-A").Should().Be(SyntheticAdmission.Unavailable);

        _launches.Should().Be(0);
    }

    [Fact]
    public void ALaunchThatThrows_KeepsTheRunHeldForItsTeardown()
    {
        var gate = Gate(_systemctl.Units);

        FluentActions.Invoking(() => gate.TryAcquire("run-A", () => throw new TimeoutException())).Should().Throw<TimeoutException>();

        gate.CurrentRunId.Should().Be("run-A");
        Acquire(gate, "run-B").Should().Be(SyntheticAdmission.Busy);
    }
}
