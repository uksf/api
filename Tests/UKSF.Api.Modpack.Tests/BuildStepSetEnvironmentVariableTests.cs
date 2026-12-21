using System;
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

public class BuildStepSetEnvironmentVariableTests
{
    [Fact]
    public async Task SetEnvironmentVariable_awaits_build_updated_callback_and_propagates_failure()
    {
        var mockVariables = new Mock<IVariablesService>();
        mockVariables.Setup(x => x.GetVariable("BUILD_STATE_UPDATE_INTERVAL"))
                     .Returns(new DomainVariableItem { Key = "BUILD_STATE_UPDATE_INTERVAL", Item = 1.0 });

        var services = new ServiceCollection().AddSingleton(mockVariables.Object)
                                              .AddSingleton(new Mock<IProcessCommandFactory>().Object)
                                              .AddSingleton(new Mock<IBuildProcessTracker>().Object)
                                              .BuildServiceProvider();

        using var cts = new CancellationTokenSource();
        var step = new BuildStep();
        step.Init(
            services,
            new Mock<IUksfLogger>().Object,
            new DomainModpackBuild
            {
                Id = "b1",
                Environment = GameEnvironment.Development,
                EnvironmentVariables = []
            },
            new ModpackBuildStep("Step") { Logs = [] },
            _ => Task.FromException(new InvalidOperationException("mongo failed")),
            () => Task.CompletedTask,
            cts
        );

        var act = () => step.SetEnvironmentVariable("ace_updated", true);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("mongo failed");
    }
}
