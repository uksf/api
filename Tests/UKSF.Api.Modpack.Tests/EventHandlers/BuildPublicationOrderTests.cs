using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Modpack.EventHandlers;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Modpack.Tests.EventHandlers;

public class BuildPublicationOrderTests
{
    private readonly IEventBus _bus = new EventBus();
    private readonly Mock<IModpackClient> _all = new();
    private readonly Mock<IModpackClient> _group = new();
    private readonly List<string> _sent = [];
    private Action<ModpackBuildSummary> _onSummary;

    public BuildPublicationOrderTests()
    {
        var hub = new Mock<IHubContext<ModpackHub, IModpackClient>>();
        var clients = new Mock<IHubClients<IModpackClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        clients.Setup(x => x.All).Returns(_all.Object);
        clients.Setup(x => x.Group("build1")).Returns(_group.Object);
        _all.Setup(x => x.ReceiveBuild(It.IsAny<ModpackBuildSummary>()))
            .Callback<ModpackBuildSummary>(summary =>
                {
                    _sent.Add($"summary finished={summary.Finished} warning={summary.HasWarning}");
                    _onSummary?.Invoke(summary);
                }
            )
            .Returns(Task.CompletedTask);
        new BuildsEventHandler(_bus, hub.Object, new Mock<IUksfLogger>().Object).Init();
    }

    [Fact]
    public async Task A_finish_cannot_overtake_an_admitted_running_step_send()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _group.Setup(x => x.ReceiveBuildStep(It.IsAny<ModpackBuildStep>()))
              .Returns(async () =>
                  {
                      entered.TrySetResult();
                      await release.Task;
                      _sent.Add("step");
                  }
              );

        SendStep(0, 1, running: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        SendBuild(5, finished: true);
        release.SetResult();
        await WaitSent(2);

        string.Join(" | ", _sent).Should().Be("step | summary finished=True warning=False");
    }

    [Fact]
    public async Task A_finish_cannot_overtake_a_terminal_step_queued_behind_a_blocked_send()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        void Note(string item)
        {
            _sent.Add(item);
            if (_sent.Count == 3)
            {
                done.TrySetResult();
            }
        }

        _onSummary = _ =>
        {
            if (_sent.Count == 3)
            {
                done.TrySetResult();
            }
        };
        _group.Setup(x => x.ReceiveBuildStep(It.IsAny<ModpackBuildStep>()))
              .Returns(() =>
                  {
                      if (Interlocked.Increment(ref calls) == 1)
                      {
                          return FirstStep();
                      }

                      Note("step");
                      return Task.CompletedTask;
                  }
              );

        SendStep(0, 1, running: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        SendStep(1, 2, running: false);
        SendBuild(5, finished: true);
        release.SetResult();
        try
        {
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"publication did not finish; sent [{string.Join(" | ", _sent)}]", exception);
        }

        string.Join(" | ", _sent).Should().Be("step | step | summary finished=True warning=False");

        async Task FirstStep()
        {
            entered.TrySetResult();
            await release.Task;
            Note("step");
        }
    }

    [Fact]
    public async Task A_running_step_for_an_unseen_slot_after_finish_is_dropped()
    {
        _group.Setup(x => x.ReceiveBuildStep(It.IsAny<ModpackBuildStep>()))
              .Callback<ModpackBuildStep>(step => _sent.Add($"step {step.Index}"))
              .Returns(Task.CompletedTask);

        SendBuild(5, finished: true);
        SendStep(3, 1, running: true);
        SendStep(4, 2, running: false);
        await WaitSent(2);

        string.Join(" | ", _sent).Should().Be("summary finished=True warning=False | step 4");
    }

    [Fact]
    public async Task Reversed_same_phase_summaries_keep_the_newer_committed_state()
    {
        SendBuild(3, finished: false, warning: true);
        SendBuild(2, finished: false, warning: false);
        SendBuild(4, finished: true, warning: true);
        await WaitSent(2);

        string.Join(" | ", _sent).Should().Be("summary finished=False warning=True | summary finished=True warning=True");
    }

    private void SendStep(int index, long revision, bool running) =>
        _bus.Send(
            new EventModel(
                EventType.Update,
                new ModpackBuildStepEventData(
                    "build1",
                    new ModpackBuildStep("Step")
                    {
                        Index = index,
                        Revision = revision,
                        Running = running,
                        Finished = !running
                    }
                ),
                ""
            )
        );

    private void SendBuild(long revision, bool finished, bool warning = false) =>
        _bus.Send(
            new EventModel(
                EventType.Update,
                new ModpackBuildEventData(
                    new DomainModpackBuild
                    {
                        Id = "build1",
                        Environment = GameEnvironment.Development,
                        Revision = revision,
                        Running = !finished,
                        Finished = finished,
                        Steps =
                        [
                            new ModpackBuildStep("Step") { BuildResult = warning ? ModpackBuildResult.Warning : ModpackBuildResult.None }
                        ]
                    }
                ),
                ""
            )
        );

    private async Task WaitSent(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_sent.Count < count)
        {
            DateTime.UtcNow.Should().BeBefore(deadline, $"only [{string.Join(" | ", _sent)}] were sent");
            await Task.Delay(10);
        }
    }
}
