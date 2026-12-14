using System.Collections.Generic;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class DevRunServiceTests
{
    [Fact]
    public async Task FinishAsync_kills_tracked_process_so_watcher_releases_gate()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                 .Returns(new SyntheticLaunchResult(TestProcess.Launched(4321), "profile", "mission"));
        _processUtilities.Setup(x => x.IsProcessAlive(It.IsAny<int>())).Returns(true);
        var live = TestProcess.Sight(TestProcess.Launched(4321).Tracked);
        _processUtilities.Setup(x => x.FindProcessById(4321)).Callback(() => live.Exit(4321)).Returns((System.Diagnostics.Process)null);

        await FinishTriggeredRun();

        _processUtilities.Verify(x => x.FindProcessById(4321), Times.Once);
    }

    [Fact]
    public async Task FinishAsync_WhenTheTrackedPidWasReused_DoesNotSignalTheStranger()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                 .Returns(new SyntheticLaunchResult(TestProcess.Launched(4321), "profile", "mission"));
        _processUtilities.Setup(x => x.IsProcessAlive(It.IsAny<int>())).Returns(true);
        TestProcess.Sight(TestProcess.Reused(TestProcess.Launched(4321).Tracked));

        await FinishTriggeredRun();

        _processUtilities.Verify(x => x.KillProcess(It.IsAny<System.Diagnostics.Process>(), It.IsAny<bool>()), Times.Never);
    }

    private async Task FinishTriggeredRun()
    {
        var sut = BuildService(pollMs: 50, timeoutSeconds: 60);
        var trigger = sut.Trigger("diag_log 1;", ["@mod"], null);
        SetupGetSingle(
            new DomainDevRun
            {
                Id = "id1",
                RunId = trigger.RunId,
                Status = DevRunStatus.Running
            }
        );

        await sut.FinishAsync(trigger.RunId);
    }
}
