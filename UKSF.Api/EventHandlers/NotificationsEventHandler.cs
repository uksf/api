using Microsoft.AspNetCore.SignalR;
using UKSF.Api.Core;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Hubs;

namespace UKSF.Api.EventHandlers;

public interface INotificationsEventHandler : IEventHandler;

public class NotificationsEventHandler : INotificationsEventHandler
{
    private readonly IEventBus _eventBus;
    private readonly IHubContext<NotificationHub, INotificationsClient> _hub;
    private readonly IUksfLogger _logger;
    private readonly INotificationPrivacy _privacy;

    public NotificationsEventHandler(
        IEventBus eventBus,
        IHubContext<NotificationHub, INotificationsClient> hub,
        IUksfLogger logger,
        INotificationPrivacy privacy
    )
    {
        _eventBus = eventBus;
        _hub = hub;
        _logger = logger;
        _privacy = privacy;
    }

    public void EarlyInit() { }

    public void Init()
    {
        _eventBus.AsObservable().SubscribeWithAsyncNext<ContextEventData<DomainNotification>>(HandleEvent, _logger.LogError);
    }

    private async Task HandleEvent(EventModel eventModel, ContextEventData<DomainNotification> contextEventData)
    {
        if (eventModel.EventType == EventType.Add)
        {
            await AddedEvent(contextEventData.Data);
        }
    }

    private async Task AddedEvent(DomainNotification notification)
    {
        var released = _privacy.Release(notification);
        if (notification is not null && released is null)
        {
            return;
        }

        await _hub.Clients.Group(released.Owner).ReceiveNotification(released);
    }
}
