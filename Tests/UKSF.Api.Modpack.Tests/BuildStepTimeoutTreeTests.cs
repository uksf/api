using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildStepTimeoutTreeTests : IDisposable
{
    private static readonly int StepTimeoutMs = OperatingSystem.IsWindows() ? 10000 : 3000;
    private readonly List<int> _spawnedPids = [];

    public void Dispose()
    {
        foreach (var pid in _spawnedPids)
        {
            TryKill(pid);
        }
    }

    [Fact]
    public async Task TimedOutStep_KillsChildProcessTree_AndFailsBuild()
    {
        var logger = new Mock<IUksfLogger>();
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable("BUILD_STATE_UPDATE_INTERVAL")).Returns(new DomainVariableItem { Key = "BUILD_STATE_UPDATE_INTERVAL", Item = 1.0 });

        var tracker = new Mock<IBuildProcessTracker>();
        var parentPid = 0;
        tracker.Setup(x => x.RegisterProcess(It.IsAny<int>(), "build-timeout-step", It.IsAny<string>()))
               .Callback<int, string, string>((pid, _, _) =>
                   {
                       parentPid = pid;
                       _spawnedPids.Add(pid);
                   }
               );

        var services = new ServiceCollection().AddSingleton(variables.Object)
                                              .AddSingleton<IProcessCommandFactory>(new ProcessCommandFactory(logger.Object))
                                              .AddSingleton(tracker.Object)
                                              .BuildServiceProvider();

        var step = new TimeoutTreeStep();
        var buildStep = new ModpackBuildStep("Timeout Step");
        var build = new DomainModpackBuild
        {
            Id = "build-timeout-step",
            Environment = GameEnvironment.Rc,
            Steps = [buildStep],
            EnvironmentVariables = []
        };

        var steps = new Mock<IBuildStepService>();
        steps.Setup(x => x.ResolveBuildStep("Timeout Step")).Returns(step);
        var builds = new Mock<IBuildsService>();
        builds.Setup(x => x.SetBuildRunning(It.IsAny<DomainModpackBuild>())).Returns(Task.CompletedTask);
        builds.Setup(x => x.UpdateBuild(It.IsAny<DomainModpackBuild>(), It.IsAny<UpdateDefinition<DomainModpackBuild>>())).Returns(Task.CompletedTask);
        builds.Setup(x => x.UpdateBuildStep(It.IsAny<DomainModpackBuild>(), It.IsAny<ModpackBuildStep>())).ReturnsAsync(true);
        builds.Setup(x => x.FailBuild(It.IsAny<DomainModpackBuild>())).ReturnsAsync(BuildFinishOutcome.Finished);

        using var cts = new CancellationTokenSource();
        var processor = new BuildProcessorService(services, steps.Object, builds.Object, logger.Object);
        await processor.ProcessBuildWithErrorHandling(build, cts);

        var childPid = buildStep.Logs.Select(log => log.Text)
                                .Where(text => text != null && text.StartsWith("CHILD:", StringComparison.Ordinal))
                                .Select(text => int.Parse(text["CHILD:".Length..].Trim()))
                                .Single();
        _spawnedPids.Add(childPid);

        parentPid.Should().BeGreaterThan(0);
        childPid.Should().BeGreaterThan(0);
        WaitForExit(parentPid).Should().BeTrue($"parent process {parentPid} should exit after step timeout");
        WaitForExit(childPid).Should().BeTrue($"child process {childPid} should exit after step timeout");
        tracker.Verify(x => x.UnregisterProcess(parentPid), Times.Once);
        builds.Verify(x => x.FailBuild(build), Times.Once);
        buildStep.BuildResult.Should().Be(ModpackBuildResult.Failed);
    }

    private static (string Executable, string Arguments) ParentChildSleepCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return ("powershell.exe",
                    "-NoProfile -NonInteractive -Command \"$c = Start-Process -FilePath cmd.exe -ArgumentList '/c','ping -n 61 127.0.0.1 >nul' -PassThru -WindowStyle Hidden; Write-Output ('CHILD:' + $c.Id); Start-Sleep 60\"");
        }

        return ("sh", "-c \"sleep 60 & echo CHILD:$!; wait\"");
    }

    private static bool WaitForExit(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WaitForExit(2000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static void TryKill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch { }
    }

    private sealed class TimeoutTreeStep : BuildStep
    {
        protected override async Task ProcessExecute()
        {
            var (executable, arguments) = ParentChildSleepCommand();
            await RunProcess(".", executable, arguments, StepTimeoutMs, log: true, redirectStderrToOutput: true);
        }
    }
}
