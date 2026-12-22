using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class FileBuildStepCancellationTests
{
    [Fact]
    public async Task ParallelProcessFiles_throws_OperationCanceledException_not_SemaphoreFullException_when_cancelled_during_wait()
    {
        var mockVariables = new Mock<IVariablesService>();
        mockVariables.Setup(x => x.GetVariable("BUILD_STATE_UPDATE_INTERVAL"))
                     .Returns(new DomainVariableItem { Key = "BUILD_STATE_UPDATE_INTERVAL", Item = 1.0 });

        var services = new ServiceCollection().AddSingleton(mockVariables.Object)
                                              .AddSingleton(new Mock<IProcessCommandFactory>().Object)
                                              .AddSingleton(new Mock<IBuildProcessTracker>().Object)
                                              .BuildServiceProvider();

        using var cts = new CancellationTokenSource();
        var step = new FileBuildStep();
        step.Init(
            services,
            new Mock<IUksfLogger>().Object,
            new DomainModpackBuild
            {
                Id = "b1",
                Environment = GameEnvironment.Development,
                EnvironmentVariables = []
            },
            new ModpackBuildStep("Files") { Logs = [] },
            _ => Task.CompletedTask,
            () => Task.CompletedTask,
            cts
        );

        var firstEntered = new TaskCompletionSource();
        var files = new List<FileInfo> { new("a.txt"), new("b.txt") };

        var task = step.ParallelProcessFiles(
            files,
            1,
            async _ =>
            {
                firstEntered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cts.Token);
            },
            () => "progress",
            "Failed"
        );

        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        var act = async () => await task;
        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
