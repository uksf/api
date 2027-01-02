using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.ScheduledActions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class SchedulerServiceTests
{
    private readonly Mock<ISchedulerContext> _mockContext;
    private readonly Mock<IScheduledActionFactory> _mockFactory;
    private readonly Mock<IClock> _mockClock;
    private readonly Mock<IUksfLogger> _mockLogger;
    private readonly SchedulerService _subject;

    public SchedulerServiceTests()
    {
        _mockContext = new Mock<ISchedulerContext>();
        _mockFactory = new Mock<IScheduledActionFactory>();
        _mockClock = new Mock<IClock>();
        _mockLogger = new Mock<IUksfLogger>();
        _mockClock.Setup(x => x.UtcNow()).Returns(DateTime.UtcNow);

        _subject = new SchedulerService(_mockContext.Object, _mockFactory.Object, _mockClock.Object, _mockLogger.Object);
    }

    [Fact]
    public async Task Load_ShouldScheduleAllJobsFromContext()
    {
        var executed = new List<string>();
        var allDone = new TaskCompletionSource();
        var action1 = new Mock<IScheduledAction>();
        action1.Setup(x => x.Run(It.IsAny<object[]>()))
               .Callback(() =>
                   {
                       lock (executed)
                       {
                           executed.Add("Action1");
                           if (executed.Count == 2) allDone.TrySetResult();
                       }
                   }
               )
               .Returns(Task.CompletedTask);
        var action2 = new Mock<IScheduledAction>();
        action2.Setup(x => x.Run(It.IsAny<object[]>()))
               .Callback(() =>
                   {
                       lock (executed)
                       {
                           executed.Add("Action2");
                           if (executed.Count == 2) allDone.TrySetResult();
                       }
                   }
               )
               .Returns(Task.CompletedTask);
        var job1 = new DomainScheduledJob { Action = "Action1", Next = DateTime.UtcNow.AddMilliseconds(-100) };
        var job2 = new DomainScheduledJob { Action = "Action2", Next = DateTime.UtcNow.AddMilliseconds(-100) };
        _mockFactory.Setup(x => x.GetScheduledAction("Action1")).Returns(action1.Object);
        _mockFactory.Setup(x => x.GetScheduledAction("Action2")).Returns(action2.Object);
        _mockContext.Setup(x => x.Get()).Returns([job1, job2]);
        _mockContext.Setup(x => x.GetSingle(job1.Id)).Returns(job1);
        _mockContext.Setup(x => x.GetSingle(job2.Id)).Returns(job2);

        _subject.Load();

        await allDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        executed.Should().BeEquivalentTo(["Action1", "Action2"]);
    }

    [Fact]
    public async Task CreateScheduledJob_ShouldReturnExistingJob_WhenActionAlreadyExists()
    {
        var existing = new DomainScheduledJob { Action = "TestAction", Interval = TimeSpan.FromMinutes(5) };
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns(existing);

        var result = await _subject.CreateScheduledJob("TestAction", DateTime.UtcNow.AddMinutes(5), TimeSpan.FromMinutes(5));

        result.Should().Be(existing);
        _mockContext.Verify(x => x.Add(It.IsAny<DomainScheduledJob>()), Times.Never);
    }

    [Fact]
    public async Task CreateScheduledJob_ShouldUpdateInterval_WhenExistingJobHasDifferentInterval()
    {
        var existing = new DomainScheduledJob { Action = "TestAction", Interval = TimeSpan.FromMinutes(5) };
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns(existing);

        await _subject.CreateScheduledJob("TestAction", DateTime.UtcNow.AddMinutes(10), TimeSpan.FromMinutes(10));

        _mockContext.Verify(
            x => x.Update(existing.Id, It.IsAny<System.Linq.Expressions.Expression<Func<DomainScheduledJob, TimeSpan>>>(), TimeSpan.FromMinutes(10)),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateScheduledJob_ShouldCreateNewJob_WhenNoExisting()
    {
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns((DomainScheduledJob)null);

        var result = await _subject.CreateScheduledJob("NewAction", DateTime.UtcNow.AddMinutes(5), TimeSpan.FromMinutes(5));

        result.Action.Should().Be("NewAction");
        result.Repeat.Should().BeTrue();
        _mockContext.Verify(x => x.Add(It.IsAny<DomainScheduledJob>()), Times.Once);
    }

    [Fact]
    public async Task CreateScheduledJob_ShouldNotSetRepeat_WhenIntervalIsZero()
    {
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns((DomainScheduledJob)null);

        var result = await _subject.CreateScheduledJob("OneTimeAction", DateTime.UtcNow.AddMinutes(5), TimeSpan.Zero);

        result.Repeat.Should().BeFalse();
    }

    [Fact]
    public async Task Cancel_ShouldDoNothing_WhenJobNotFound()
    {
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns((DomainScheduledJob)null);

        await _subject.Cancel(x => x.Action == "NonExistent");

        _mockContext.Verify(x => x.Delete(It.IsAny<DomainScheduledJob>()), Times.Never);
    }

    [Fact]
    public async Task Cancel_ShouldDeleteJob_WhenFound()
    {
        var job = new DomainScheduledJob { Action = "TestAction" };
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns(job);

        await _subject.Cancel(x => x.Action == "TestAction");

        _mockContext.Verify(x => x.Delete(job), Times.Once);
    }

    [Fact]
    public async Task Schedule_ShouldExecuteAction_WhenJobTimeHasPassed()
    {
        var executed = new TaskCompletionSource();
        var mockAction = new Mock<IScheduledAction>();
        mockAction.Setup(x => x.Run(It.IsAny<object[]>())).Callback(() => executed.TrySetResult()).Returns(Task.CompletedTask);
        _mockFactory.Setup(x => x.GetScheduledAction("TestAction")).Returns(mockAction.Object);
        _mockClock.Setup(x => x.UtcNow()).Returns(DateTime.UtcNow);

        var job = new DomainScheduledJob
        {
            Action = "TestAction",
            Next = DateTime.UtcNow.AddMilliseconds(-100),
            Repeat = false
        };
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainScheduledJob> { job });
        _mockContext.Setup(x => x.GetSingle(It.IsAny<string>())).Returns(job);

        _subject.Load();

        await executed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        mockAction.Verify(x => x.Run(It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task Schedule_ShouldLogError_WhenActionThrows()
    {
        var errorLogged = new TaskCompletionSource();
        var mockAction = new Mock<IScheduledAction>();
        mockAction.Setup(x => x.Run(It.IsAny<object[]>())).ThrowsAsync(new InvalidOperationException("action failed"));
        _mockFactory.Setup(x => x.GetScheduledAction("FailAction")).Returns(mockAction.Object);
        _mockClock.Setup(x => x.UtcNow()).Returns(DateTime.UtcNow);
        _mockLogger.Setup(x => x.LogError(It.IsAny<Exception>())).Callback(() => errorLogged.TrySetResult());

        var job = new DomainScheduledJob
        {
            Action = "FailAction",
            Next = DateTime.UtcNow.AddMilliseconds(-100),
            Repeat = false
        };
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainScheduledJob> { job });
        _mockContext.Setup(x => x.GetSingle(It.IsAny<string>())).Returns(job);

        _subject.Load();

        await errorLogged.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _mockLogger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task Schedule_ShouldDeleteNonRepeatingJob_AfterExecution()
    {
        var deleted = new TaskCompletionSource();
        var mockAction = new Mock<IScheduledAction>();
        mockAction.Setup(x => x.Run(It.IsAny<object[]>())).Returns(Task.CompletedTask);
        _mockFactory.Setup(x => x.GetScheduledAction("OneTimeAction")).Returns(mockAction.Object);
        _mockClock.Setup(x => x.UtcNow()).Returns(DateTime.UtcNow);
        _mockContext.Setup(x => x.Delete(It.IsAny<DomainScheduledJob>())).Callback(() => deleted.TrySetResult()).Returns(Task.CompletedTask);

        var job = new DomainScheduledJob
        {
            Action = "OneTimeAction",
            Next = DateTime.UtcNow.AddMilliseconds(-100),
            Repeat = false
        };
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainScheduledJob> { job });
        _mockContext.Setup(x => x.GetSingle(It.IsAny<string>())).Returns(job);

        _subject.Load();

        await deleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _mockContext.Verify(x => x.Delete(job), Times.Once);
    }

    [Fact]
    public async Task CreateAndScheduleJob_ShouldCreateAndSchedule()
    {
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns((DomainScheduledJob)null);
        _mockClock.Setup(x => x.UtcNow()).Returns(DateTime.UtcNow);

        await _subject.CreateAndScheduleJob("TestAction", DateTime.UtcNow.AddHours(1), TimeSpan.FromHours(1));

        _mockContext.Verify(x => x.Add(It.IsAny<DomainScheduledJob>()), Times.Once);
    }

    [Fact]
    public async Task CreateScheduledJob_ShouldCreateSeparateJobs_WhenSameActionWithDifferentParameters()
    {
        DomainScheduledJob storedJob = null;
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>()))
                    .Returns<Func<DomainScheduledJob, bool>>(predicate => storedJob is not null && predicate(storedJob) ? storedJob : null);
        _mockContext.Setup(x => x.Add(It.IsAny<DomainScheduledJob>())).Callback<DomainScheduledJob>(job => storedJob ??= job).Returns(Task.CompletedTask);

        var first = await _subject.CreateScheduledJob("SharedAction", DateTime.UtcNow.AddMinutes(30), TimeSpan.Zero, "code-1");
        var second = await _subject.CreateScheduledJob("SharedAction", DateTime.UtcNow.AddMinutes(30), TimeSpan.Zero, "code-2");

        first.Should().NotBe(second);
        _mockContext.Verify(x => x.Add(It.IsAny<DomainScheduledJob>()), Times.Exactly(2));
    }

    [Fact]
    public async Task CreateScheduledJob_ShouldReuseJob_WhenSameActionWithSameParameters()
    {
        DomainScheduledJob storedJob = null;
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainScheduledJob, bool>>()))
                    .Returns<Func<DomainScheduledJob, bool>>(predicate => storedJob is not null && predicate(storedJob) ? storedJob : null);
        _mockContext.Setup(x => x.Add(It.IsAny<DomainScheduledJob>())).Callback<DomainScheduledJob>(job => storedJob ??= job).Returns(Task.CompletedTask);

        var first = await _subject.CreateScheduledJob("SharedAction", DateTime.UtcNow.AddMinutes(30), TimeSpan.Zero, "code-1");
        var second = await _subject.CreateScheduledJob("SharedAction", DateTime.UtcNow.AddMinutes(30), TimeSpan.Zero, "code-1");

        first.Should().Be(second);
        _mockContext.Verify(x => x.Add(It.IsAny<DomainScheduledJob>()), Times.Once);
    }

    [Fact]
    public async Task RepeatingJob_ShouldRunAgain_WhenSavingItsNextTimeFails()
    {
        var failure = new TimeoutException("mongo is away");
        var runs = 0;
        var ranTwice = new TaskCompletionSource();
        var action = new Mock<IScheduledAction>();
        action.Setup(x => x.Run(It.IsAny<object[]>()))
              .Callback(() =>
                  {
                      if (Interlocked.Increment(ref runs) == 2) ranTwice.TrySetResult();
                  }
              )
              .Returns(Task.CompletedTask);
        var job = new DomainScheduledJob
        {
            Action = "Repeating",
            Next = DateTime.UtcNow.AddMilliseconds(-50),
            Interval = TimeSpan.FromMilliseconds(100),
            Repeat = true
        };
        _mockFactory.Setup(x => x.GetScheduledAction("Repeating")).Returns(action.Object);
        _mockContext.Setup(x => x.Get()).Returns([job]);
        _mockContext.Setup(x => x.GetSingle(job.Id)).Returns(job);
        _mockContext.SetupSequence(x => x.Update(
                                       job.Id,
                                       It.IsAny<System.Linq.Expressions.Expression<Func<DomainScheduledJob, DateTime>>>(),
                                       It.IsAny<DateTime>()
                                   )
                    )
                    .ThrowsAsync(failure)
                    .Returns(Task.CompletedTask)
                    .Returns(new TaskCompletionSource().Task);

        _subject.Load();

        await ranTwice.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _mockLogger.Verify(x => x.LogError(failure), Times.Once);
    }
}
