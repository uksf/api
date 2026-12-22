using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Services;

public abstract class SyntheticSlotFixture : IDisposable
{
    protected readonly TempDirectory _temp = new("uksf-synthetic");
    protected readonly ArmaSyntheticLaunchGate _gate;
    protected readonly Mock<IProcessUtilities> _processes = new();
    protected readonly Mock<IDevRunLauncher> _devLauncher = new();
    protected readonly Mock<IDevRunsContext> _devRuns = new();
    protected readonly Mock<IGameDataExportProcessLauncher> _exportLauncher = new();
    protected readonly Mock<IGameDataExportsContext> _exports = new();
    private readonly Dictionary<int, ProcessSighting> _sightings = [];
    private readonly Dictionary<int, int> _reads = [];
    private readonly System.Collections.Concurrent.ConcurrentBag<UpdateDefinition<DomainDevRun>> _devRunUpdates = [];

    private protected int DevRunStatusWrites(DevRunStatus status)
    {
        var registry = BsonSerializer.SerializerRegistry;
        var args = new RenderArgs<DomainDevRun>(registry.GetSerializer<DomainDevRun>(), registry);
        var expected = Builders<DomainDevRun>.Update.Set(x => x.Status, status).Render(args)["$set"].AsBsonDocument.Elements.Single();
        return _devRunUpdates.Count(update => update.Render(args)["$set"].AsBsonDocument.Contains(expected));
    }

    protected SyntheticSlotFixture()
    {
        _gate = new ArmaSyntheticLaunchGate(null, "test", _temp.Combine("synthetic.lock"), TimeSpan.FromMilliseconds(200), new Mock<IUksfLogger>().Object);
        _gate.Open();
        OwnedProcesses.SightingReader.Value = processId =>
        {
            lock (_sightings)
            {
                _reads[processId] = _reads.GetValueOrDefault(processId) + 1;
                return _sightings.GetValueOrDefault(processId, new ProcessSighting(ProcessSight.Absent));
            }
        };
        _devLauncher.Setup(x => x.CleanUpPreviousRuns()).Returns([]);
        _devRuns.Setup(x => x.UpdateIfMatched(It.IsAny<Expression<Func<DomainDevRun, bool>>>(), It.IsAny<UpdateDefinition<DomainDevRun>>()))
                .Callback<Expression<Func<DomainDevRun, bool>>, UpdateDefinition<DomainDevRun>>((_, update) => _devRunUpdates.Add(update))
                .ReturnsAsync(true);
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>()))
                       .Returns(() => new GameDataExportLaunchResult(4242, ExportOutput, "c*", "s*", "r*"));
    }

    protected string ExportOutput => _temp.Combine("output");
    protected string ExportDestination => _temp.Combine("published");

    public virtual void Dispose() => _temp.Dispose();

    private protected void Sight(int processId, ProcessSight sight, TrackedProcess identity = null)
    {
        lock (_sightings)
        {
            _sightings[processId] = new ProcessSighting(sight, identity?.StartedAt, identity?.BootId, identity?.StartTicks);
        }
    }

    protected DevRunService DevRuns(IArmaSyntheticLaunchGate gate = null, IProcessUtilities processes = null) =>
        new(
            _devLauncher.Object,
            _devRuns.Object,
            processes ?? _processes.Object,
            gate ?? _gate,
            new Mock<IVariablesService>().Object,
            new Mock<IUksfLogger>().Object,
            20,
            30
        );

    protected GameDataExportService Exports(int timeoutSeconds = 30, IArmaSyntheticLaunchGate gate = null, IProcessUtilities processes = null)
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = ExportDestination });
        return new GameDataExportService(
            _exportLauncher.Object,
            _exports.Object,
            processes ?? _processes.Object,
            variables.Object,
            new Mock<IUksfLogger>().Object,
            gate ?? _gate,
            20,
            timeoutSeconds
        );
    }

    protected void LaunchDevRun(SyntheticLaunchResult launch) =>
        _devLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<int>()))
                    .Returns(launch);

    private int Reads(int processId)
    {
        lock (_sightings) return _reads.GetValueOrDefault(processId);
    }

    protected Task ProbedAgain(params int[] processIds)
    {
        var before = processIds.Select(Reads).ToArray();
        return WaitUntilAsync(() => processIds.Select((processId, index) => Reads(processId) >= before[index] + 2).All(x => x));
    }

    protected async Task ExpectSlotHeldThenReleasedAfterExit(Func<bool> triggerAgain, params int[] processIds)
    {
        await ProbedAgain(processIds);
        triggerAgain().Should().BeFalse();
        foreach (var processId in processIds) Sight(processId, ProcessSight.Absent);
        await WaitForRelease();
        triggerAgain().Should().BeTrue();
    }

    protected async Task WaitForRelease()
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_gate.CurrentRunId is not null && DateTime.UtcNow < deadline) await Task.Delay(20);
    }

    protected static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline);
            await Task.Delay(20);
        }
    }
}
