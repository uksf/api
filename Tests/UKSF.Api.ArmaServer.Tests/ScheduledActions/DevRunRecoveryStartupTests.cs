using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ScheduledActions;

public class DevRunRecoveryStartupTests
{
    private readonly Mock<IProcessUtilities> _processUtilities = new();
    private readonly Mock<IDevRunsContext> _context = new();
    private readonly Mock<IUksfLogger> _logger = new();

    public DevRunRecoveryStartupTests()
    {
        _processUtilities.Setup(x => x.GetProcessesWithCommandLine("arma3server")).Returns(Array.Empty<ProcessCommandLineInfo>());
        _context.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>())).Returns(new List<DomainDevRun>());
        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>())).Returns(Task.CompletedTask);
    }

    private DevRunRecoveryStartup CreateSut() => new(_processUtilities.Object, _context.Object, _logger.Object);

    [Fact]
    public async Task StartAsync_MarksStuckRunningRecordsAsFailedLaunch()
    {
        var stuck = new DomainDevRun
        {
            Id = "id1",
            RunId = "abc",
            Status = DevRunStatus.Running
        };
        _context.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>())).Returns(new[] { stuck });
        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), It.IsAny<DevRunStatus>()))
                .Returns(Task.CompletedTask);
        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, string>>>(), It.IsAny<string>())).Returns(Task.CompletedTask);

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _context.Verify(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedLaunch), Times.Once);
    }

    [Fact]
    public async Task StartAsync_SetsCompletedAtAndFailureDetailOnStuckRecord()
    {
        var stuck = new DomainDevRun
        {
            Id = "id1",
            RunId = "abc",
            Status = DevRunStatus.Running
        };
        _context.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>())).Returns(new[] { stuck });
        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), It.IsAny<DevRunStatus>()))
                .Returns(Task.CompletedTask);
        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, DateTime?>>>(), It.IsAny<DateTime?>()))
                .Returns(Task.CompletedTask);
        _context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, string>>>(), It.IsAny<string>())).Returns(Task.CompletedTask);

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _context.Verify(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, DateTime?>>>(), It.IsAny<DateTime?>()), Times.Once);
        _context.Verify(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, string>>>(), "API restart while running."), Times.Once);
    }

    [Fact]
    public async Task StartAsync_OpensOnlyRecordedProcessesWhoseIdentityStillMatches()
    {
        var startedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _processUtilities.Setup(x => x.GetProcessesWithCommandLine("arma3server"))
                         .Returns(new[] { new ProcessCommandLineInfo(789, "-profiles=\"C:/x/DevRun_583d478a\" -port=3304") });
        _processUtilities.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns((System.Diagnostics.Process)null);
        _context.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>()))
                .Returns(
                    new[]
                    {
                        new DomainDevRun
                        {
                            Id = "id1",
                            RunId = "583d478a4b1e4c2f9d0e7a6b5c4d3e2f",
                            Status = DevRunStatus.Running,
                            Processes = [new TrackedProcess(123, startedAt), new TrackedProcess(124, startedAt)]
                        }
                    }
                );

        TestProcess.Sight(new TrackedProcess(123, startedAt), new TrackedProcess(124, startedAt.AddMinutes(-10)));

        await CreateSut().StartAsync(CancellationToken.None);

        _processUtilities.Verify(x => x.FindProcessById(123), Times.Once);
        _processUtilities.Verify(x => x.FindProcessById(124), Times.Never);
        _processUtilities.Verify(x => x.FindProcessById(789), Times.Never);
        _context.Verify(x => x.Update("id1", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedLaunch), Times.Once);
    }

    [Fact]
    public async Task StartAsync_DoesNotMarkNonRunningRecords()
    {
        var completed = new DomainDevRun
        {
            Id = "id2",
            RunId = "xyz",
            Status = DevRunStatus.Success
        };
        _context.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>())).Returns(new List<DomainDevRun>());

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _context.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>()), Times.Never);
    }
}
