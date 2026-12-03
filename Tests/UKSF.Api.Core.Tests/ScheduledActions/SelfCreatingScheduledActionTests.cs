using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.ScheduledActions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.ScheduledActions;

public class SelfCreatingScheduledActionTests
{
    private readonly List<DomainScheduledJob> _jobs = [];
    private readonly Mock<IVariablesService> _mockVariablesService = new();
    private readonly SchedulerService _schedulerService;

    public SelfCreatingScheduledActionTests()
    {
        Mock<ISchedulerContext> mockContext = new();
        mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns<Func<DomainScheduledJob, bool>>(p => _jobs.FirstOrDefault(p));
        mockContext.Setup(x => x.Add(It.IsAny<DomainScheduledJob>())).Callback<DomainScheduledJob>(_jobs.Add).Returns(Task.CompletedTask);
        mockContext.Setup(x => x.Delete(It.IsAny<DomainScheduledJob>())).Callback<DomainScheduledJob>(job => _jobs.Remove(job)).Returns(Task.CompletedTask);
        _schedulerService = new SchedulerService(
            mockContext.Object,
            new Mock<IScheduledActionFactory>().Object,
            new Mock<IClock>().Object,
            new Mock<IUksfLogger>().Object
        );
    }

    [Fact]
    public async Task CreateSelf_CreatesJob_WhenScheduledJobsFeatureIsOn()
    {
        _mockVariablesService.Setup(x => x.GetFeatureState("SCHEDULED_JOBS")).Returns(true);

        await new TestAction(_schedulerService, _mockVariablesService.Object).CreateSelf();

        _jobs.Select(x => x.Action).Should().Equal("TestAction");
    }

    [Fact]
    public async Task CreateSelf_CreatesNothing_WhenScheduledJobsFeatureIsOff()
    {
        await new TestAction(_schedulerService, _mockVariablesService.Object).CreateSelf();

        _jobs.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateSelf_DeletesItsExistingJob_WhenScheduledJobsFeatureIsOff()
    {
        _jobs.Add(new DomainScheduledJob { Action = "TestAction" });
        _jobs.Add(new DomainScheduledJob { Action = "OtherAction" });

        await new TestAction(_schedulerService, _mockVariablesService.Object).CreateSelf();

        _jobs.Select(x => x.Action).Should().Equal("OtherAction");
    }

    private sealed class TestAction(ISchedulerService schedulerService, IVariablesService variablesService)
        : SelfCreatingScheduledAction(schedulerService, variablesService)
    {
        public override DateTime NextRun => new(2026, 12, 4, 4, 0, 0, DateTimeKind.Utc);
        public override TimeSpan RunInterval => TimeSpan.FromDays(1);
        public override string Name => "TestAction";
    }
}
