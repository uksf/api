using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Services;

public interface INotificationPrivacy
{
    DomainNotification Release(DomainNotification notification);
}

public sealed class PassThroughNotificationPrivacy : INotificationPrivacy
{
    public DomainNotification Release(DomainNotification notification) => notification;
}
