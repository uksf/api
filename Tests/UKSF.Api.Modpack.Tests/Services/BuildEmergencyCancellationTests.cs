using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Services;

public sealed class BuildEmergencyCancellationTests : IDisposable
{
    private readonly BuildRunnerFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Emergency_cleanup_signals_a_live_runner_before_killing_so_a_killed_child_cannot_fail_it()
    {
        var live = await _fixture.Seed("Main");
        var orphan = await _fixture.Seed("Orphan");
        var killed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = DateTime.UtcNow.AddMinutes(-10);
        _fixture.Tracker.Setup(x => x.GetTrackedProcesses())
                .Returns([new TrackedProcess(101, live.Id, "live child", started), new TrackedProcess(202, orphan.Id, "orphan child", started)]);
        _fixture.Tracker.Setup(x => x.KillTrackedProcesses(It.IsAny<string>()))
                .Callback<string>(id =>
                    {
                        if (id is null || id == live.Id)
                        {
                            killed.TrySetResult();
                        }
                    }
                )
                .Returns(1);
        var step = new ScriptedStep(
            "Main",
            async token =>
            {
                var cancelled = Task.Delay(Timeout.Infinite, token);
                if (await Task.WhenAny(killed.Task, cancelled) == killed.Task)
                {
                    throw new Exception("Process failed with exit code 1");
                }

                await cancelled;
            }
        );
        _fixture.Resolve(step);
        var queue = new BuildQueueService(_fixture.Processor(), _fixture.Logger.Object);
        queue.QueueBuild(live);
        await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await _fixture.Modpack(queue).EmergencyCleanupStuckBuilds();

        var stored = await _fixture.WaitFinished(live.Id);
        stored.BuildResult.Should().Be(ModpackBuildResult.Cancelled, $"{live.Id} finished as {stored.BuildResult}");
        stored.Steps[0].BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        _fixture.Tracker.Verify(x => x.KillTrackedProcesses(live.Id), Times.Never);
        _fixture.Tracker.Verify(x => x.KillTrackedProcesses(null), Times.Never);
        _fixture.Tracker.Verify(x => x.KillTrackedProcesses(orphan.Id), Times.Once);
    }

    [Fact]
    public async Task Cancelling_after_a_warning_step_keeps_the_warning_and_records_cancelled()
    {
        var build = await _fixture.Seed("Warn", "Wait");
        var warn = new ScriptedStep("Warn", _ => Task.CompletedTask) { WarnOnProcess = true };
        var wait = ScriptedStep.UntilCancelled("Wait");
        _fixture.Resolve(warn, wait);
        var queue = new BuildQueueService(_fixture.Processor(), _fixture.Logger.Object);
        queue.QueueBuild(build);
        await wait.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        queue.CancelLiveRunner(build.Id).Should().BeTrue();

        var stored = await _fixture.WaitFinished(build.Id);
        stored.BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        stored.Steps[0].BuildResult.Should().Be(ModpackBuildResult.Warning);
        stored.Steps[1].BuildResult.Should().Be(ModpackBuildResult.Cancelled);
    }
}
