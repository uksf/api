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

public class BuildsEventHandlerTests
{
    private readonly IEventBus _eventBus = new EventBus();
    private readonly Mock<IModpackClient> _mockAllClients = new();
    private readonly Mock<IModpackClient> _mockBuildGroup = new();

    public BuildsEventHandlerTests()
    {
        Mock<IHubContext<ModpackHub, IModpackClient>> mockHub = new();
        Mock<IHubClients<IModpackClient>> mockHubClients = new();
        mockHub.Setup(x => x.Clients).Returns(mockHubClients.Object);
        mockHubClients.Setup(x => x.All).Returns(_mockAllClients.Object);
        mockHubClients.Setup(x => x.Group("build1")).Returns(_mockBuildGroup.Object);

        new BuildsEventHandler(_eventBus, mockHub.Object, new Mock<IUksfLogger>().Object).Init();
    }

    private static DomainModpackBuild Build(GameEnvironment environment)
    {
        return new DomainModpackBuild
        {
            Id = "build1",
            Environment = environment,
            Running = true,
            Steps =
            [
                new ModpackBuildStep("Prep") { BuildResult = ModpackBuildResult.Warning, Logs = [new ModpackBuildStepLogItem { Text = "log" }] }
            ]
        };
    }

    [Theory]
    [InlineData(EventType.Add)]
    [InlineData(EventType.Update)]
    public void A_release_candidate_change_is_broadcast_as_a_summary(EventType eventType)
    {
        _eventBus.Send(new EventModel(eventType, new ModpackBuildEventData(Build(GameEnvironment.Rc)), ""));

        _mockAllClients.Verify(
            x => x.ReceiveReleaseCandidateBuild(It.Is<ModpackBuildSummary>(summary => summary.Id == "build1" && summary.Running && summary.HasWarning)),
            Times.Once
        );
        _mockAllClients.Verify(x => x.ReceiveBuild(It.IsAny<ModpackBuildSummary>()), Times.Never);
    }

    [Fact]
    public void A_dev_build_change_is_broadcast_as_a_summary()
    {
        _eventBus.Send(new EventModel(EventType.Update, new ModpackBuildEventData(Build(GameEnvironment.Development)), ""));

        _mockAllClients.Verify(x => x.ReceiveBuild(It.Is<ModpackBuildSummary>(summary => summary.Id == "build1" && summary.HasSteps)), Times.Once);
        _mockAllClients.Verify(x => x.ReceiveReleaseCandidateBuild(It.IsAny<ModpackBuildSummary>()), Times.Never);
    }

    [Fact]
    public void A_step_change_goes_with_its_logs_only_to_the_build_group()
    {
        var step = new ModpackBuildStep("Prep") { Logs = [new ModpackBuildStepLogItem { Text = "log" }] };

        _eventBus.Send(new EventModel(EventType.Update, new ModpackBuildStepEventData("build1", step), ""));

        _mockBuildGroup.Verify(x => x.ReceiveBuildStep(It.Is<ModpackBuildStep>(sent => sent.Logs.Count == 1)), Times.Once);
        _mockAllClients.Invocations.Should().BeEmpty();
    }
}
