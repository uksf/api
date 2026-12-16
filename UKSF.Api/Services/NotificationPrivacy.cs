using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public class NotificationPrivacy(IAccountContext accounts, IPermissionsService permissions) : INotificationPrivacy
{
    public DomainNotification Release(DomainNotification notification)
    {
        if (notification is null || !Recruitment(notification))
        {
            return notification;
        }

        var released = Copy(notification);
        released.Quote = null;
        if (released.Kind == NotificationKind.NewReply)
        {
            released.Message = string.IsNullOrEmpty(released.Actor) ? "A comment was updated" : $"{released.Actor} replied to a comment";
        }

        if (CanRead(notification))
        {
            return released;
        }

        released.Message = notification.Kind == NotificationKind.Application ? "An application was updated" : "A comment was updated";
        released.Link = null;
        released.Actor = null;
        released.Subject = null;
        released.Detail = null;
        released.Quote = null;
        released.Change = null;
        return released;
    }

    private bool CanRead(DomainNotification notification)
    {
        if (notification.Link == "/application")
        {
            return true;
        }

        var owner = accounts.GetSingle(notification.Owner);
        var roles = owner is null ? null : permissions.GrantPermissions(owner);
        return roles?.Contains(Permissions.Admin) == true || roles?.Contains(Permissions.Recruiter) == true;
    }

    private static bool Recruitment(DomainNotification notification)
    {
        var link = notification.Link;
        return link == "/application" || link?.StartsWith("/recruitment/") == true;
    }

    private static DomainNotification Copy(DomainNotification notification)
    {
        return new DomainNotification
        {
            Id = notification.Id,
            Owner = notification.Owner,
            Icon = notification.Icon,
            Kind = notification.Kind,
            Message = notification.Message,
            Link = notification.Link,
            Actor = notification.Actor,
            Subject = notification.Subject,
            Detail = notification.Detail,
            Quote = notification.Quote,
            Change = notification.Change,
            Read = notification.Read,
            Timestamp = notification.Timestamp
        };
    }
}
