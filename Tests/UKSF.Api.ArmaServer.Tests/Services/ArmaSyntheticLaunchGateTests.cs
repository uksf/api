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
    private const string OwnMain = "uksf-arma@synthetic-production-main.service";
    private const string OwnHeadlessClient = "uksf-arma@synthetic-production-hc0.service";
    private readonly FakeSystemctl _systemctl = new();
    private readonly TempDirectory _temp = new("uksf-synthetic-gate");
    private int _launches;

    public void Dispose()
    {
        _systemctl.Dispose();
        _temp.Dispose();
    }

    private ArmaSyntheticLaunchGate Gate(LaunchUnits units, bool open = true, TimeSpan? acceptanceWait = null)
    {
        var gate = new ArmaSyntheticLaunchGate(
            units,
            "Production",
            _temp.Combine("synthetic.lock"),
            TimeSpan.FromMilliseconds(100),
            new Mock<IUksfLogger>().Object,
            acceptanceWait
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

    private ArmaSyntheticLaunchGate GateHoldingARun(LaunchUnits units = null)
    {
        var gate = Gate(units ?? _systemctl.Units);
        gate.TryAcquire("run-A", () => _systemctl.Set(OwnMain, FakeUnitState.Active)).Should().Be(SyntheticAdmission.Acquired);
        return gate;
    }

    private bool StartHeadlessClient(ArmaSyntheticLaunchGate gate, string runId = "run-A") =>
        gate.TryStartHeadlessClient(runId, OwnHeadlessClient, () => _systemctl.Set(OwnHeadlessClient, FakeUnitState.Active));

    [Theory]
    [InlineData(FakeUnitState.Active, FakeUnitState.Inactive, true)]
    [InlineData(FakeUnitState.Active, FakeUnitState.Failed, true)]
    [InlineData(FakeUnitState.Active, FakeUnitState.Active, false)]
    [InlineData(FakeUnitState.Active, FakeUnitState.Activating, false)]
    [InlineData(FakeUnitState.Active, FakeUnitState.Queued, false)]
    [InlineData(FakeUnitState.Active, FakeUnitState.QueryError, false)]
    [InlineData(FakeUnitState.Inactive, FakeUnitState.Inactive, false)]
    [InlineData(FakeUnitState.Activating, FakeUnitState.Inactive, false)]
    [InlineData(FakeUnitState.QueryError, FakeUnitState.Inactive, false)]
    public void HeadlessClient_StartsOnlyWhileItsMainIsActiveAndNoOtherEnvironmentUnitIsLive(FakeUnitState main, FakeUnitState other, bool starts)
    {
        var gate = GateHoldingARun();
        _systemctl.Set(OwnMain, main);
        _systemctl.Set(OtherMain, other);

        StartHeadlessClient(gate).Should().Be(starts);

        _systemctl.StateOf(OwnHeadlessClient).Should().Be(starts ? FakeUnitState.Active : null);
    }

    [Fact]
    public void HeadlessClient_IsRefusedWhenTheUnitListCannotBeRead()
    {
        var gate = GateHoldingARun();
        _systemctl.ListFails = true;

        StartHeadlessClient(gate).Should().BeFalse();
    }

    [Fact]
    public void HeadlessClient_OfARunTheGateDoesNotHold_IsRefused()
    {
        var gate = GateHoldingARun();

        StartHeadlessClient(gate, "run-B").Should().BeFalse();
    }

    [Fact]
    public void HeadlessClient_IsRefusedWhileAnotherHolderHasTheHostLock()
    {
        var gate = GateHoldingARun();
        using var held = new FileStream(_temp.Combine("synthetic.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        StartHeadlessClient(gate).Should().BeFalse();
    }

    [Theory]
    [InlineData(OwnMain)]
    [InlineData(OwnHeadlessClient)]
    public void StartThatTimesOut_KeepsTheHostLockUntilSystemdShowsTheUnit(string unit)
    {
        var shows = 0;
        bool? lockFreeWhileUnknown = null;
        var units = new LaunchUnits(
            arguments =>
            {
                if (arguments[0] == "show" && arguments[^1] == unit && _systemctl.StateOf(unit) == FakeUnitState.QueryError && ++shows == 3)
                {
                    lockFreeWhileUnknown = HostLockFree();
                    _systemctl.Set(unit, FakeUnitState.Active);
                }

                return _systemctl.Run(arguments);
            },
            _systemctl.SpecDirectory
        );
        Action start = () =>
        {
            _systemctl.Set(unit, FakeUnitState.QueryError);
            throw new TimeoutException();
        };

        Action startUnit = unit == OwnMain
            ? () => Gate(units).TryAcquire("run-A", start)
            : () => GateHoldingARun(units).TryStartHeadlessClient("run-A", unit, start);
        startUnit.Should().Throw<TimeoutException>();

        shows.Should().Be(3);
        lockFreeWhileUnknown.Should().BeFalse();
        HostLockFree().Should().BeTrue();
    }

    [Fact]
    public void StartThatTimesOut_StopsWaitingAndReleasesHostLockWhenUnitStaysUnknown()
    {
        var logger = new Mock<IUksfLogger>();
        var gate = new ArmaSyntheticLaunchGate(
            _systemctl.Units,
            "Production",
            _temp.Combine("synthetic.lock"),
            TimeSpan.FromMilliseconds(100),
            logger.Object,
            TimeSpan.FromMilliseconds(150)
        );
        gate.Open();
        Action start = () =>
        {
            _systemctl.Set(OwnMain, FakeUnitState.QueryError);
            throw new TimeoutException();
        };

        FluentActions.Invoking(() => gate.TryAcquire("run-A", start)).Should().Throw<TimeoutException>();

        HostLockFree().Should().BeTrue();
        logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains(OwnMain) && message.Contains("unknown"))), Times.Once);
    }

    private bool HostLockFree()
    {
        try
        {
            using var probe = new FileStream(_temp.Combine("synthetic.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
