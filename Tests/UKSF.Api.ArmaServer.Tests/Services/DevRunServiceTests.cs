using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class DevRunServiceTests : IDisposable
{
    private readonly Mock<IDevRunLauncher> _launcher = new();
    private readonly Mock<IDevRunsContext> _context = new();
    private readonly Mock<IProcessUtilities> _processUtilities = new();
    private readonly Mock<IArmaSyntheticLaunchGate> _gate = new();
    private readonly Mock<IVariablesService> _variablesService = new();
    private readonly Mock<IUksfLogger> _logger = new();

    private readonly string _tempResultsDir;
    private DomainDevRun _storedRecord;

    public DevRunServiceTests()
    {
        _tempResultsDir = Path.Combine(Path.GetTempPath(), "dev-run-results-" + Guid.NewGuid());
        Directory.CreateDirectory(_tempResultsDir);

        _launcher.Setup(x => x.CleanUpPreviousRuns()).Returns([]);
        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
             .Returns((string _, Action launch) =>
                 {
                     launch();
                     return SyntheticAdmission.Acquired;
                 }
             );

        _context.Setup(x => x.Add(It.IsAny<DomainDevRun>()))
                .Callback<DomainDevRun>(r =>
                    {
                        r.Id = "test-mongo-id";
                        _storedRecord = r;
                    }
                )
                .Returns(Task.CompletedTask);

        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>())).Returns(Task.CompletedTask);

        _variablesService.Setup(x => x.GetVariable("SERVER_PATH_DEV_RUN_RESULTS"))
                         .Returns(new DomainVariableItem { Key = "SERVER_PATH_DEV_RUN_RESULTS", Item = _tempResultsDir });
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempResultsDir))
            {
                Directory.Delete(_tempResultsDir, true);
            }
        }
        catch { }
    }

    private DevRunService BuildService(int pollMs = 50, int timeoutSeconds = 5) =>
        new(_launcher.Object, _context.Object, _processUtilities.Object, _gate.Object, _variablesService.Object, _logger.Object, pollMs, timeoutSeconds);

    [Fact]
    public void Trigger_returns_AlreadyRunning_when_gate_held()
    {
        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>())).Returns(SyntheticAdmission.Busy);
        _gate.SetupGet(x => x.CurrentRunId).Returns("existing-run-id");

        var sut = BuildService();
        var result = sut.Trigger("diag_log 1;", [], null);

        result.Outcome.Should().Be(DevRunTriggerOutcome.AlreadyRunning);
        result.RunId.Should().Be("existing-run-id");
        _launcher.Verify(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()), Times.Never);
    }

    [Fact]
    public async Task Trigger_returns_BadModPaths_when_launcher_throws_InvalidModPathException()
    {
        var released = new TaskCompletionSource();
        _gate.Setup(x => x.Release(It.IsAny<string>())).Callback(() => released.TrySetResult());
        var missingPaths = new List<string> { "/missing/mod1", "/missing/mod2" };
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                 .Throws(new InvalidModPathException(missingPaths));

        var sut = BuildService();
        var result = sut.Trigger("diag_log 1;", ["/missing/mod1", "/missing/mod2"], null);

        result.Outcome.Should().Be(DevRunTriggerOutcome.BadModPaths);
        result.MissingPaths.Should().BeEquivalentTo(missingPaths);
        await released.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _gate.Verify(x => x.Release(It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public void Trigger_BadModPaths_ReleasesTheSlotOnTheCallingThread()
    {
        var testThread = Environment.CurrentManagedThreadId;
        int? releaseThread = null;
        _gate.Setup(x => x.Release(It.IsAny<string>())).Callback(() => releaseThread = Environment.CurrentManagedThreadId);
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                 .Throws(new InvalidModPathException(["/missing/mod"]));

        var sut = BuildService();
        var result = sut.Trigger("diag_log 1;", ["/missing/mod"], null);

        result.Outcome.Should().Be(DevRunTriggerOutcome.BadModPaths);
        releaseThread.Should().Be(testThread);
    }

    [Fact]
    public void Trigger_launches_then_persists_the_initial_record()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                 .Returns(new SyntheticLaunchResult(TestProcess.Launched(1234), "profile", "mission"));

        var sut = BuildService();
        var result = sut.Trigger("diag_log \"hello\";", ["@mod1"], null);

        result.Outcome.Should().Be(DevRunTriggerOutcome.Started);
        result.RunId.Should().NotBeNullOrEmpty();

        _context.Verify(
            x => x.Add(
                It.Is<DomainDevRun>(r => r.RunId == result.RunId &&
                                         r.Sqf == "diag_log \"hello\";" &&
                                         r.Status == DevRunStatus.Running &&
                                         r.Mods.Count == 1 &&
                                         r.Mods[0] == "@mod1"
                )
            ),
            Times.Once
        );

        _launcher.Verify(x => x.Launch(result.RunId, "diag_log \"hello\";", It.Is<IReadOnlyList<string>>(m => m.Count == 1)), Times.Once);
    }
}
