using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.EventHandlers;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Events.Handlers;

public class CommentThreadEventHandlerTests
{
    private readonly CommentThreadEventHandler _commentThreadEventHandler;
    private readonly IEventBus _eventBus;
    private readonly Mock<ICommentThreadClient> _mockClient = new();

    public CommentThreadEventHandlerTests()
    {
        Mock<IMongoCollectionFactory> mockDataCollectionFactory = new();
        Mock<ICommentThreadService> mockCommentThreadService = new();
        Mock<IUksfLogger> mockLoggingService = new();
        Mock<IHubContext<CommentThreadHub, ICommentThreadClient>> mockHub = new();
        Mock<IHubClients<ICommentThreadClient>> mockHubClients = new();
        _eventBus = new EventBus();

        mockDataCollectionFactory.Setup(x => x.CreateMongoCollection<DomainCommentThread>(It.IsAny<string>()));
        mockCommentThreadService.Setup(x => x.FormatComment(It.IsAny<DomainComment>())).Returns(null);

        mockHub.Setup(x => x.Clients).Returns(mockHubClients.Object);
        mockHubClients.Setup(x => x.Client(It.IsAny<string>())).Returns(_mockClient.Object);
        var connections = new LiveConnections();
        connections.Join(LiveDelivery.Comment, "c1", "member", "thread");
        var access = new Mock<ICommentThreadAccess>();
        access.Setup(x => x.ReadersFor(It.IsAny<string>())).Returns((string userId) => userId == "member");
        var delivery = new LiveDelivery(
            connections,
            new Mock<IBoardService>().Object,
            new BoardAccess(
                new Mock<UKSF.Api.Core.Context.IAccountContext>().Object,
                new Mock<UKSF.Api.Core.Services.IUnitsService>().Object,
                Mock.Of<UKSF.Api.Services.IPermissionsService>()
            ),
            access.Object,
            new Mock<IHubContext<BoardHub, IBoardClient>>().Object,
            mockHub.Object
        );

        _commentThreadEventHandler = new CommentThreadEventHandler(_eventBus, delivery, mockCommentThreadService.Object, mockLoggingService.Object);
    }

    [Fact]
    public void ShouldNotRunEventOnUpdate()
    {
        _commentThreadEventHandler.Init();

        _eventBus.Send(new EventModel(EventType.Update, new CommentThreadEventData(string.Empty, new DomainComment()), ""));

        _mockClient.Verify(x => x.ReceiveComment(It.IsAny<object>()), Times.Never);
        _mockClient.Verify(x => x.DeleteComment(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ShouldRunAddedOnAdd()
    {
        _commentThreadEventHandler.Init();

        _eventBus.Send(new EventModel(EventType.Add, new CommentThreadEventData("thread", new DomainComment()), ""));

        _mockClient.Verify(x => x.ReceiveComment(It.IsAny<object>()), Times.Once);
        _mockClient.Verify(x => x.DeleteComment(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ShouldRunDeletedOnDelete()
    {
        _commentThreadEventHandler.Init();

        _eventBus.Send(new EventModel(EventType.Delete, new CommentThreadEventData("thread", new DomainComment()), ""));

        _mockClient.Verify(x => x.ReceiveComment(It.IsAny<object>()), Times.Never);
        _mockClient.Verify(x => x.DeleteComment(It.IsAny<string>()), Times.Once);
    }
}
