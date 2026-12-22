using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticSlotTests : SyntheticSlotFixture
{
    [Fact]
    public async Task GameDataExportWhoseIdentityIsUnreadable_HoldsTheSlotUntilItsPidIsGone()
    {
        Sight(4242, ProcessSight.Unreadable);
        var sut = Exports();

        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("5.0.0").Outcome == TriggerOutcome.Started, 4242);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task ExportWhoseKillSignalFails_KeepsTheSlotUntilExitIsProven()
    {
        var dedicated = TestProcess.Launched(4321);
        Sight(4321, ProcessSight.Present, dedicated.Tracked);
        _processes.Setup(x => x.FindProcessById(4321)).Returns(Process.GetCurrentProcess());
        _processes.Setup(x => x.KillProcess(It.IsAny<Process>())).Throws(new Win32Exception(5));
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>()))
                       .Returns(new GameDataExportLaunchResult(4321, ExportOutput, "c*", "s*", "r*", dedicated.Tracked));
        var sut = Exports(0);

        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);

        await WaitUntilAsync(() => _processes.Invocations.Any(x => x.Method.Name == nameof(IProcessUtilities.KillProcess)));
        _gate.CurrentRunId.Should().NotBeNull();
        sut.Trigger("5.1.0").Outcome.Should().Be(TriggerOutcome.AlreadyRunning);

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("5.1.0").Outcome == TriggerOutcome.Started, 4321);
    }
}
