using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.AppStart;
using UKSF.Api.Core.ScheduledActions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.AppStart;

public class StartServicesCreateSelfTests
{
    [Fact]
    public async Task CreateSelfScheduledJobs_waits_for_all_CreateSelf_tasks_to_complete()
    {
        var tcs1 = new TaskCompletionSource();
        var tcs2 = new TaskCompletionSource();
        var action1 = new Mock<ISelfCreatingScheduledAction>();
        var action2 = new Mock<ISelfCreatingScheduledAction>();
        action1.Setup(x => x.CreateSelf()).Returns(tcs1.Task);
        action2.Setup(x => x.CreateSelf()).Returns(tcs2.Task);

        var services = new ServiceCollection();
        services.AddSingleton(new VerifyMode(null, null));
        services.AddSingleton(action1.Object);
        services.AddSingleton(action2.Object);
        using var provider = services.BuildServiceProvider();

        var runTask = Task.Run(() => provider.CreateSelfScheduledJobs());

        await Task.Delay(100);
        runTask.IsCompleted.Should().BeFalse();

        tcs1.SetResult();
        await Task.Delay(50);
        runTask.IsCompleted.Should().BeFalse();

        tcs2.SetResult();
        await runTask;
        runTask.IsCompletedSuccessfully.Should().BeTrue();
    }
}
