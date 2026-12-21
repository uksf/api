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

public class WorkshopModExecuteConsumerTests
{
    private readonly Mock<IWorkshopModsContext> _workshopModsContext = new();
    private readonly Mock<IWorkshopModsProcessingService> _processingService = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IInstallOperation> _installOperation = new();
    private readonly Mock<IUpdateOperation> _updateOperation = new();
    private readonly WorkshopModExecuteConsumer _consumer;

    public WorkshopModExecuteConsumerTests()
    {
        _consumer = new WorkshopModExecuteConsumer(
            _installOperation.Object,
            _updateOperation.Object,
            _processingService.Object,
            _workshopModsContext.Object,
            _logger.Object
        );
    }

    [Fact]
    public async Task Consume_WhenInstallExecuteSucceeds_ShouldPublishCompleteWithFilesChanged()
    {
        _installOperation.Setup(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
                         .ReturnsAsync(OperationResult.Successful());

        var context = TestHelpers.CreateContext(
            new WorkshopModExecuteCommand
            {
                WorkshopModId = "mod1",
                OperationType = WorkshopModOperationType.Install,
                SelectedPbos = ["a.pbo"]
            }
        );
        WorkshopModExecuteComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModExecuteComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModExecuteComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.WorkshopModId.Should().Be("mod1");
        _installOperation.Verify(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Consume_WhenUpdateExecuteSucceeds_ShouldPublishCompleteWithUpdateStatus()
    {
        _updateOperation.Setup(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync(OperationResult.Successful());

        var context = TestHelpers.CreateContext(
            new WorkshopModExecuteCommand
            {
                WorkshopModId = "mod1",
                OperationType = WorkshopModOperationType.Update,
                SelectedPbos = ["a.pbo"]
            }
        );
        WorkshopModExecuteComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModExecuteComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModExecuteComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.WorkshopModId.Should().Be("mod1");
        _updateOperation.Verify(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Consume_WhenExecuteFails_ShouldPublishFaulted()
    {
        _installOperation.Setup(x => x.ExecuteAsync("mod1", It.IsAny<List<string>>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
                         .ReturnsAsync(OperationResult.Failure("mod1 not found"));

        var context = TestHelpers.CreateContext(
            new WorkshopModExecuteCommand
            {
                WorkshopModId = "mod1",
                OperationType = WorkshopModOperationType.Install,
                SelectedPbos = ["a.pbo"]
            }
        );
        WorkshopModOperationFaulted published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModOperationFaulted>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModOperationFaulted, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.ErrorMessage.Should().Contain("not found");
        published.FaultedState.Should().Be("Executing");
    }
}
