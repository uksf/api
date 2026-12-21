using FluentAssertions;
using MassTransit;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.WorkshopModProcessing;
using UKSF.Api.Modpack.WorkshopModProcessing.Consumers;
using UKSF.Api.Modpack.WorkshopModProcessing.Operations;
using Xunit;

namespace UKSF.Api.Modpack.Tests.WorkshopModProcessing.Consumers;

public class WorkshopModUninstallConsumerTests
{
    private readonly Mock<IWorkshopModsContext> _workshopModsContext = new();
    private readonly Mock<IWorkshopModsProcessingService> _processingService = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IUninstallOperation> _uninstallOperation = new();
    private readonly WorkshopModUninstallConsumer _consumer;

    public WorkshopModUninstallConsumerTests()
    {
        _consumer = new WorkshopModUninstallConsumer(_uninstallOperation.Object, _processingService.Object, _workshopModsContext.Object, _logger.Object);
    }

    [Fact]
    public async Task Consume_WhenUninstallSucceeds_ShouldPublishCompleteWithFilesChanged()
    {
        _uninstallOperation.Setup(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
                           .ReturnsAsync(OperationResult.Successful());

        var context = TestHelpers.CreateContext(new WorkshopModUninstallInternalCommand { WorkshopModId = "mod1" });
        WorkshopModUninstallComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModUninstallComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModUninstallComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.WorkshopModId.Should().Be("mod1");
        published.FilesChanged.Should().BeTrue();
    }

    [Fact]
    public async Task Consume_WhenUninstallSucceeds_WithNoFilesChanged_ShouldPublishFilesChangedFalse()
    {
        _uninstallOperation.Setup(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
                           .ReturnsAsync(OperationResult.Successful(filesChanged: false));

        var context = TestHelpers.CreateContext(new WorkshopModUninstallInternalCommand { WorkshopModId = "mod1" });
        WorkshopModUninstallComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModUninstallComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModUninstallComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.FilesChanged.Should().BeFalse();
    }

    [Fact]
    public async Task Consume_WhenUninstallFails_ShouldPublishFaulted()
    {
        _uninstallOperation.Setup(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
                           .ReturnsAsync(OperationResult.Failure("mod1 not found"));

        var context = TestHelpers.CreateContext(new WorkshopModUninstallInternalCommand { WorkshopModId = "mod1" });
        WorkshopModOperationFaulted published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModOperationFaulted>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModOperationFaulted, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.FaultedState.Should().Be("Uninstalling");
        published.ErrorMessage.Should().Contain("not found");
    }
}
