using Microsoft.AspNetCore.SignalR;
using UKSF.Api.Core;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;
using UKSF.Api.Signalr;

namespace UKSF.Api.EventHandlers;

public interface ICommentThreadEventHandler : IEventHandler;

public class CommentThreadEventHandler : ICommentThreadEventHandler
{
    private readonly ICommentThreadService _commentThreadService;
    private readonly IEventBus _eventBus;
    private readonly LiveDelivery _delivery;
    private readonly IUksfLogger _logger;

    public CommentThreadEventHandler(IEventBus eventBus, LiveDelivery delivery, ICommentThreadService commentThreadService, IUksfLogger logger)
    {
        _eventBus = eventBus;
        _delivery = delivery;
        _commentThreadService = commentThreadService;
        _logger = logger;
    }

    public void EarlyInit() { }

    public void Init()
    {
        _eventBus.AsObservable().SubscribeWithAsyncNext<CommentThreadEventData>(HandleEvent, _logger.LogError);
    }

    private async Task HandleEvent(EventModel eventModel, CommentThreadEventData commentThreadEventData)
    {
        switch (eventModel.EventType)
        {
            case EventType.Add:    await AddedEvent(commentThreadEventData.CommentThreadId, commentThreadEventData.Comment); break;
            case EventType.Delete: await DeletedEvent(commentThreadEventData.CommentThreadId, commentThreadEventData.Comment); break;
            case EventType.Update: break;
        }
    }

    private Task AddedEvent(string id, DomainComment comment)
    {
        return _delivery.SendComment(id, client => client.ReceiveComment(_commentThreadService.FormatComment(comment)));
    }

    private Task DeletedEvent(string id, MongoObject comment)
    {
        return _delivery.SendComment(id, client => client.DeleteComment(comment.Id));
    }
}
