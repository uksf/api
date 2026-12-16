using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class RunnerOwnershipTests
{
    [Theory]
    [InlineData("start")]
    [InlineData("skip")]
    [InlineData("update")]
    [InlineData("success")]
    [InlineData("cancel")]
    [InlineData("failure")]
    [InlineData("restore-append")]
    [InlineData("restore-start")]
    public async Task A_losing_runner_stops_without_a_terminal_write(string point)
    {
        var builds = new Mock<IBuildsService>();
        var steps = new Mock<IBuildStepService>();
        var build = new DomainModpackBuild
        {
            Id = $"build-{point}",
            Environment = point is "cancel" or "failure" or "restore-append" or "restore-start" ? GameEnvironment.Release : GameEnvironment.Development,
            Steps = [new ModpackBuildStep("Main")]
        };
        var main = new ScriptedStep("Main");
        var restore = new ScriptedStep("Restore");
        var next = new ScriptedStep("Next");
        if (point == "skip")
        {
            build.Steps.Add(new ModpackBuildStep("Next"));
            main.Guards = false;
        }

        var cts = new CancellationTokenSource();
        var writes = 0;
        builds.Setup(x => x.UpdateBuildStep(build, It.IsAny<ModpackBuildStep>())).Returns(() => Task.FromResult(++writes != RejectOn(point)));
        steps.Setup(x => x.ResolveBuildStep("Main")).Returns(main);
        steps.Setup(x => x.ResolveBuildStep("Next")).Returns(next);
        steps.Setup(x => x.ResolveBuildStep("Restore")).Returns(restore);
        steps.Setup(x => x.GetStepsForReleaseRestore()).Returns([new ModpackBuildStep("Restore")]);
        Wire(point, main, restore, cts);

        await new BuildProcessorService(new Mock<IServiceProvider>().Object, steps.Object, builds.Object, new Mock<IUksfLogger>().Object)
            .ProcessBuildWithErrorHandling(build, cts);

        var terminals = builds.Invocations.Select(invocation => invocation.Method.Name)
                              .Where(name => name is "FailBuild" or "CancelBuild" or "SucceedBuild")
                              .ToList();
        var later = main.Called.Concat(restore.Called).Concat(next.Called).Where(call => !Allowed(point).Contains(call)).ToList();
        (terminals.Count + later.Count).Should()
                                       .Be(
                                           0,
                                           $"{point} on {build.Id} lost the write and still did [{string.Join(", ", terminals)}] later [{string.Join(", ", later)}]"
                                       );
    }

    private static int RejectOn(string point) =>
        point switch
        {
            "start"                                                  => 1,
            "skip" or "update" or "success" or "cancel" or "failure" => 2,
            "restore-append"                                         => 3,
            "restore-start"                                          => 4,
            _                                                        => throw new ArgumentOutOfRangeException(nameof(point), point, "unknown rejection point")
        };

    private static HashSet<string> Allowed(string point) =>
        point switch
        {
            "start"                       => ["Main:start"],
            "skip"                        => ["Main:start", "Main:skip"],
            "update"                      => ["Main:start", "Main:setup", "Main:process"],
            "success"                     => ["Main:start", "Main:setup", "Main:process", "Main:succeed"],
            "cancel"                      => ["Main:start", "Main:setup", "Main:process", "Main:cancel"],
            "failure" or "restore-append" => ["Main:start", "Main:setup", "Main:process", "Main:fail"],
            "restore-start"               => ["Main:start", "Main:setup", "Main:process", "Main:fail", "Restore:start"],
            _                             => throw new ArgumentOutOfRangeException(nameof(point), point, "unknown rejection point")
        };

    private static void Wire(string point, ScriptedStep main, ScriptedStep restore, CancellationTokenSource cts)
    {
        main.OnStart = main.Commit;
        main.OnSkip = main.Commit;
        main.OnProcess = () =>
        {
            if (point == "update")
            {
                return main.Commit();
            }

            if (point == "cancel")
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }

            if (point is "failure" or "restore-append" or "restore-start")
            {
                throw new InvalidOperationException($"{point} failed before the write");
            }

            return Task.CompletedTask;
        };
        main.OnSucceed = main.Commit;
        main.OnFail = point is "failure" or "restore-append" or "restore-start" ? main.Commit : () => Task.CompletedTask;
        main.OnCancel = main.Commit;
        restore.OnStart = restore.Commit;
        restore.OnSetup = restore.Commit;
    }

    private sealed class ScriptedStep(string name) : IBuildStep
    {
        private Func<Task> _commit = () => Task.CompletedTask;
        public List<string> Called { get; } = [];
        public bool Guards { get; set; } = true;
        public Func<Task> OnStart { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnSkip { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnSetup { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnProcess { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnSucceed { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnFail { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnCancel { get; set; } = () => Task.CompletedTask;
        public Task Commit() => _commit();

        public void Init(
            IServiceProvider serviceProvider,
            IUksfLogger logger,
            DomainModpackBuild modpackBuild,
            ModpackBuildStep modpackBuildStep,
            Func<UpdateDefinition<DomainModpackBuild>, Task> buildUpdatedCallback,
            Func<Task> stepUpdatedCallback,
            CancellationTokenSource cancellationTokenSource
        )
        {
            _commit = stepUpdatedCallback;
        }

        public Task Start() => Run("start", OnStart);
        public bool CheckGuards() => Guards;
        public Task Setup() => Run("setup", OnSetup);
        public Task Process() => Run("process", OnProcess);
        public Task Succeed() => Run("succeed", OnSucceed);
        public Task Fail(Exception exception) => Run("fail", OnFail);
        public Task Cancel() => Run("cancel", OnCancel);
        public void Warning(string message) { }
        public Task Skip() => Run("skip", OnSkip);

        private Task Run(string call, Func<Task> action)
        {
            Called.Add($"{name}:{call}");
            return action();
        }
    }
}
