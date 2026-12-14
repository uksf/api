using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class DevRunServiceTeardownTests
{
    [Fact]
    public async Task Run_end_cleans_up_artifacts_before_releasing_the_gate()
    {
        var calls = new List<string>();
        var released = new TaskCompletionSource();
        var launcher = new Mock<IDevRunLauncher>();
        launcher.Setup(x => x.CleanUpPreviousRuns()).Callback(() => calls.Add("cleanup")).Returns(["C:/profiles/DevRun_abcdef01/x: locked"]);
        launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), null, 0))
                .Returns(new SyntheticLaunchResult(TestProcess.Launched(4321), "profile", "mission"));
        var gate = new Mock<IArmaSyntheticLaunchGate>();
        gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
            .Returns((string _, Action launch) =>
                {
                    launch();
                    return SyntheticAdmission.Acquired;
                }
            );
        gate.Setup(x => x.Release(It.IsAny<string>()))
            .Callback(() =>
                {
                    calls.Add("release");
                    released.TrySetResult();
                }
            );
        var context = new Mock<IDevRunsContext>();
        context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>())).Returns(Task.CompletedTask);
        var processUtilities = new Mock<IProcessUtilities>();
        var logger = new Mock<IUksfLogger>();

        var sut = new DevRunService(
            launcher.Object,
            context.Object,
            processUtilities.Object,
            gate.Object,
            new Mock<IVariablesService>().Object,
            logger.Object,
            10,
            5
        );
        sut.Trigger("diag_log 1;", ["@mod"], null);
        await released.Task.WaitAsync(TimeSpan.FromSeconds(5));

        calls.Should().Equal("cleanup", "cleanup", "release");
        logger.Verify(x => x.LogWarning("Dev run cleanup could not delete C:/profiles/DevRun_abcdef01/x: locked"), Times.Exactly(2));
    }
}
