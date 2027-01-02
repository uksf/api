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

public class SchedulerServiceFailureTests
{
    private readonly Mock<ISchedulerContext> _mockContext;
    private readonly Mock<IScheduledActionFactory> _mockFactory;
    private readonly Mock<IClock> _mockClock;
    private readonly Mock<IUksfLogger> _mockLogger;
    private readonly SchedulerService _subject;

    public SchedulerServiceFailureTests()
    {
        _mockContext = new Mock<ISchedulerContext>();
        _mockFactory = new Mock<IScheduledActionFactory>();
        _mockClock = new Mock<IClock>();
        _mockLogger = new Mock<IUksfLogger>();
        _mockClock.Setup(x => x.UtcNow()).Returns(DateTime.UtcNow);

        _subject = new SchedulerService(_mockContext.Object, _mockFactory.Object, _mockClock.Object, _mockLogger.Object);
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

    [Fact]
    public async Task Job_ShouldStillRun_WhenCheckingForCancellationFails()
    {
        var failure = new TimeoutException("mongo is away");
        var ran = new TaskCompletionSource();
        var action = new Mock<IScheduledAction>();
        action.Setup(x => x.Run(It.IsAny<object[]>())).Callback(() => ran.TrySetResult()).Returns(Task.CompletedTask);
        var job = new DomainScheduledJob { Action = "Once", Next = DateTime.UtcNow.AddMilliseconds(100) };
        _mockFactory.Setup(x => x.GetScheduledAction("Once")).Returns(action.Object);
        _mockContext.Setup(x => x.Get()).Returns([job]);
        _mockContext.Setup(x => x.GetSingle(job.Id)).Throws(failure);

        _subject.Load();

        await ran.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _mockLogger.Verify(x => x.LogError(failure), Times.Once);
    }
}
