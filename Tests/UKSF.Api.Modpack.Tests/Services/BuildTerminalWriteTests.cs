using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Services;

public sealed class BuildTerminalWriteTests : IDisposable
{
    private readonly BuildRunnerFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData("success", ModpackBuildResult.Success, ModpackBuildResult.Success)]
    [InlineData("failure", ModpackBuildResult.Failed, ModpackBuildResult.Failed)]
    [InlineData("cancellation", ModpackBuildResult.Cancelled, ModpackBuildResult.Cancelled)]
    public async Task A_rejected_terminal_step_write_is_reconciled_before_the_runner_completes(
        string path,
        ModpackBuildResult buildResult,
        ModpackBuildResult stepResult
    )
    {
        var build = await _fixture.Seed("Main");
        using var source = new CancellationTokenSource();
        var step = new ScriptedStep(
            "Main",
            path switch
            {
                "success" => _ => Task.CompletedTask,
                "failure" => _ => throw new InvalidOperationException("step broke"),
                _         => token => Task.Delay(Timeout.Infinite, token)
            }
        );
        _fixture.Resolve(step);

        var runner = _fixture.Processor(new RejectingBuilds(_fixture.Builds)).ProcessBuildWithErrorHandling(build, source);
        if (path == "cancellation")
        {
            await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await source.CancelAsync();
        }

        await runner.WaitAsync(TimeSpan.FromSeconds(10));

        var stored = await _fixture.Stored(build.Id);
        stored.Finished.Should().BeTrue($"{path} runner completed while {build.Id} stayed open with step running={stored.Steps[0].Running}");
        stored.BuildResult.Should().Be(buildResult);
        stored.Steps[0].Running.Should().BeFalse();
        stored.Steps[0].BuildResult.Should().Be(stepResult);
    }

    [Fact]
    public async Task A_terminal_write_that_cannot_be_reconciled_ends_the_runner_unresolved()
    {
        var build = await _fixture.Seed("Main");
        var step = new ScriptedStep("Main", _ => throw new InvalidOperationException("step broke"))
        {
            FailError = new InvalidOperationException("fail write broke")
        };
        _fixture.Resolve(step);

        var act = () => _fixture.Processor().ProcessBuildWithErrorHandling(build, new CancellationTokenSource());

        var error = await act.Should().ThrowAsync<InvalidOperationException>($"{build.Id} runner reported normal completion");
        error.Which.Message.Should().Contain(build.Id).And.Contain("Failed");
        (await _fixture.Stored(build.Id)).Finished.Should().BeFalse();
    }
}
