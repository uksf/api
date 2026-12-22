using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class GameDataExportServiceTests : IDisposable
{
    private readonly Mock<IGameDataExportProcessLauncher> _launcher = new();
    private readonly Mock<IGameDataExportsContext> _context = new();
    private readonly Mock<IProcessUtilities> _processUtilities = new();
    private readonly Mock<IVariablesService> _variablesService = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IArmaSyntheticLaunchGate> _gate = new();

    private readonly List<DomainGameDataExport> _persistedRecords = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public GameDataExportServiceTests()
    {
        _context.Setup(x => x.Add(It.IsAny<DomainGameDataExport>())).Returns(Task.CompletedTask);
        _context.Setup(x => x.Replace(It.IsAny<DomainGameDataExport>()))
                .Callback<DomainGameDataExport>(record => _persistedRecords.Add(record))
                .Returns(Task.CompletedTask);

        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
             .Returns((string _, Action launch) =>
                 {
                     launch();
                     return SyntheticAdmission.Acquired;
                 }
             );
        _gate.Setup(x => x.Release(It.IsAny<string>())).Callback(() => _released.TrySetResult());
        OwnedProcesses.SightingReader.Value = processId => _alive.TryGetValue(processId, out var alive) && alive()
            ? new ProcessSighting(ProcessSight.Present, DateTime.UnixEpoch, "test-boot", -1)
            : new ProcessSighting(ProcessSight.Absent);
    }

    private readonly Dictionary<int, Func<bool>> _alive = [];

    private void Alive(int processId, Func<bool> alive) => _alive[processId] = alive;

    private GameDataExportService CreateSut()
    {
        return new GameDataExportService(_launcher.Object, _context.Object, _processUtilities.Object, _variablesService.Object, _logger.Object, _gate.Object);
    }

    private GameDataExportService CreateFastSut()
    {
        return new GameDataExportService(
            _launcher.Object,
            _context.Object,
            _processUtilities.Object,
            _variablesService.Object,
            _logger.Object,
            _gate.Object,
            pollMs: 100,
            timeoutSeconds: 5
        );
    }

    private GameDataExportService CreateSutWithFastTimeouts(int pollMs, int timeoutSeconds)
    {
        return new GameDataExportService(
            _launcher.Object,
            _context.Object,
            _processUtilities.Object,
            _variablesService.Object,
            _logger.Object,
            _gate.Object,
            pollMs: pollMs,
            timeoutSeconds: timeoutSeconds
        );
    }

    private static DomainVariableItem CreateVariable(string key, object item) => new() { Key = key, Item = item };

    private void SetupVariable(string key, string value)
    {
        _variablesService.Setup(x => x.GetVariable(key)).Returns(CreateVariable(key, value));
    }

    private readonly TempDirectory _temp = new("uksf-gde");

    private string NewTempDir() => Directory.CreateDirectory(_temp.Combine(Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => _temp.Dispose();

    private static GameDataExportLaunchResult LaunchResult(int processId, string outDir, string version) =>
        new(
            processId,
            outDir,
            ConfigGlob: $"config_*_uksf-{version}.cpp",
            CbaSettingsGlob: $"cba_settings_*_uksf-{version}.sqf",
            CbaSettingsReferenceGlob: $"cba_settings_reference_*_uksf-{version}.json",
            TestProcess.Launched(processId).Tracked
        );

    private async Task<DomainGameDataExport> WaitForPersistedRecord(int maxWaitMs = 5000)
    {
        await _released.Task.WaitAsync(TimeSpan.FromMilliseconds(maxWaitMs));
        _persistedRecords.Should().NotBeEmpty("the run released its slot without persisting a finished DomainGameDataExport");
        return _persistedRecords.Last();
    }

    private static string CompleteConfig(int padBytes) => "class CfgPatches {\n\tpad = \"" + new string('x', padBytes) + "\";\n};\n";

    private static string TruncatedConfig(int padBytes) =>
        "class CfgPatches {\n\tpad = \"" + new string('x', padBytes) + "\";\n\tclass CommunicationsMedium {\n";

    [Fact]
    public void Trigger_returns_AlreadyRunning_when_gate_is_held()
    {
        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>())).Returns(SyntheticAdmission.Busy);
        _gate.SetupGet(x => x.CurrentRunId).Returns("active-run");

        var sut = CreateSut();

        var result = sut.Trigger("5.0.0");

        result.Outcome.Should().Be(TriggerOutcome.AlreadyRunning);
        result.RunId.Should().Be("active-run");
        _launcher.Verify(x => x.Launch(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void Trigger_WhenLaunchThrowsBeforeAProcessStarts_ReleasesTheSlotOnTheCallingThread()
    {
        var testThread = Environment.CurrentManagedThreadId;
        int? releaseThread = null;
        _gate.Setup(x => x.Release(It.IsAny<string>())).Callback(() => releaseThread = Environment.CurrentManagedThreadId);
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>())).Throws(new InvalidOperationException("mods missing"));

        var act = () => CreateSut().Trigger("5.0.0");

        act.Should().Throw<InvalidOperationException>().WithMessage("mods missing");
        releaseThread.Should().Be(testThread);
    }

    [Fact]
    public void Trigger_WhenGateFree_Starts_WhenGateHeld_SecondReturnsAlreadyRunning()
    {
        var capturedRunId = "";
        var callCount = 0;
        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
             .Returns((string id, Action launch) =>
                 {
                     callCount++;
                     if (callCount == 1)
                     {
                         capturedRunId = id;
                         launch();
                         return SyntheticAdmission.Acquired;
                     }

                     return SyntheticAdmission.Busy;
                 }
             );
        _gate.SetupGet(x => x.CurrentRunId).Returns(() => capturedRunId);

        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>())).Returns(LaunchResult(4242, "C:/uksf_exports", "5-23-9"));

        var sut = CreateSut();

        var first = sut.Trigger("5.23.9");
        var second = sut.Trigger("5.23.9");

        first.Outcome.Should().Be(TriggerOutcome.Started);
        second.Outcome.Should().Be(TriggerOutcome.AlreadyRunning);
        second.RunId.Should().Be(first.RunId);
    }

    [Fact]
    public void GetStatus_BeforeAnyTrigger_ReturnsPendingWithEmptyId()
    {
        var sut = CreateSut();
        var status = sut.GetStatus();
        status.RunId.Should().Be("");
        status.Status.Should().Be(GameDataExportStatus.Pending);
        status.StartedAt.Should().BeNull();
    }

    [Fact]
    public void GetStatus_AfterTrigger_ReturnsRunningWithRunIdAndTimestamp()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>())).Returns(LaunchResult(4242, "C:/uksf_exports", "5-23-9"));

        var sut = CreateSut();
        var trigger = sut.Trigger("5.23.9");
        var status = sut.GetStatus();
        status.RunId.Should().Be(trigger.RunId);
        status.Status.Should().Be(GameDataExportStatus.Running);
        status.StartedAt.Should().NotBeNull();
    }
}
