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

public class WorkshopModCheckConsumerTests
{
    private readonly Mock<IWorkshopModsContext> _workshopModsContext = new();
    private readonly Mock<IWorkshopModsProcessingService> _processingService = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IInstallOperation> _installOperation = new();
    private readonly Mock<IUpdateOperation> _updateOperation = new();
    private readonly WorkshopModCheckConsumer _consumer;

    public WorkshopModCheckConsumerTests()
    {
        _consumer = new WorkshopModCheckConsumer(
            _installOperation.Object,
            _updateOperation.Object,
            _processingService.Object,
            _workshopModsContext.Object,
            _logger.Object
        );
    }

    [Fact]
    public async Task Consume_WhenInstallCheckSucceeds_WithIntervention_ShouldPublishCheckComplete()
    {
        _installOperation.Setup(x => x.CheckAsync("mod1", It.IsAny<CancellationToken>()))
                         .ReturnsAsync(OperationResult.Successful(interventionRequired: true, availablePbos: ["new.pbo"]));

        var context = TestHelpers.CreateContext(new WorkshopModCheckCommand { WorkshopModId = "mod1", OperationType = WorkshopModOperationType.Install });
        WorkshopModCheckComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModCheckComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModCheckComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.InterventionRequired.Should().BeTrue();
        published.AvailablePbos.Should().BeEquivalentTo(["new.pbo"]);
        _installOperation.Verify(x => x.CheckAsync("mod1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Consume_WhenUpdateCheckSucceeds_WithoutIntervention_ShouldPublishCheckCompleteWithAvailablePbos()
    {
        var availablePbos = new List<string> { "a.pbo", "b.pbo" };
        _updateOperation.Setup(x => x.CheckAsync("mod1", It.IsAny<CancellationToken>())).ReturnsAsync(OperationResult.Successful(availablePbos: availablePbos));

        var context = TestHelpers.CreateContext(new WorkshopModCheckCommand { WorkshopModId = "mod1", OperationType = WorkshopModOperationType.Update });
        WorkshopModCheckComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModCheckComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModCheckComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.InterventionRequired.Should().BeFalse();
        published.AvailablePbos.Should().BeEquivalentTo(availablePbos);
        _updateOperation.Verify(x => x.CheckAsync("mod1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Consume_WhenRootMod_ShouldPublishNoInterventionRequired()
    {
        _installOperation.Setup(x => x.CheckAsync("mod1", It.IsAny<CancellationToken>())).ReturnsAsync(OperationResult.Successful());

        var context = TestHelpers.CreateContext(new WorkshopModCheckCommand { WorkshopModId = "mod1", OperationType = WorkshopModOperationType.Install });
        WorkshopModCheckComplete published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModCheckComplete>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModCheckComplete, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.InterventionRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Consume_WhenCheckFails_ShouldPublishFaulted()
    {
        _installOperation.Setup(x => x.CheckAsync("mod1", It.IsAny<CancellationToken>())).ReturnsAsync(OperationResult.Failure("mod1 not found"));

        var context = TestHelpers.CreateContext(new WorkshopModCheckCommand { WorkshopModId = "mod1", OperationType = WorkshopModOperationType.Install });
        WorkshopModOperationFaulted published = null;
        context.Setup(x => x.Publish(It.IsAny<WorkshopModOperationFaulted>(), It.IsAny<CancellationToken>()))
               .Callback<WorkshopModOperationFaulted, CancellationToken>((msg, _) => published = msg)
               .Returns(Task.CompletedTask);

        await _consumer.Consume(context.Object);

        published.Should().NotBeNull();
        published!.FaultedState.Should().Be("Checking");
        published.ErrorMessage.Should().Contain("not found");
    }
}
