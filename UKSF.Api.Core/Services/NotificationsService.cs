using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Queries;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Signalr.Hubs;

namespace UKSF.Api.Core.Services;

public interface INotificationsService
{
    void Add(DomainNotification notification);
    void SendTeamspeakNotification(IEnumerable<int> clientDbIds, string rawMessage);
    IEnumerable<DomainNotification> GetNotificationsForContext();
    Task MarkNotificationsAsRead(List<string> ids);
    Task Delete(List<string> ids);
}

public class NotificationsService(
    IAccountContext accountContext,
    INotificationsContext notificationsContext,
    ISendTemplatedEmailCommand sendTemplatedEmailCommand,
    IHubContext<NotificationHub, INotificationsClient> notificationsHub,
    IHttpContextService httpContextService,
    IObjectIdConversionService objectIdConversionService,
    IEventBus eventBus,
    IVariablesService variablesService,
    IUksfLogger logger,
    IOptions<AppSettings> appSettings,
    INotificationPrivacy notificationPrivacy
) : INotificationsService
{
    public void SendTeamspeakNotification(IEnumerable<int> clientDbIds, string rawMessage)
    {
        if (NotificationsGloballyDisabled())
        {
            return;
        }

        rawMessage = rawMessage.Replace("<a href='", "[url]").Replace("'>", "[/url]").Replace("</a>", "");
        eventBus.Send(new TeamspeakMessageEventData(clientDbIds, rawMessage), nameof(SendTeamspeakNotification));
    }

    public IEnumerable<DomainNotification> GetNotificationsForContext()
    {
        var contextId = httpContextService.GetUserId();
        return notificationsContext.Get(x => x.Owner == contextId).Select(notificationPrivacy.Release);
    }

    public void Add(DomainNotification notification)
    {
        if (notification == null)
        {
            return;
        }

        _ = AddNotificationAsync(notification);
    }

    public async Task MarkNotificationsAsRead(List<string> ids)
    {
        var contextId = httpContextService.GetUserId();
        await notificationsContext.UpdateMany(x => x.Owner == contextId && ids.Contains(x.Id), Builders<DomainNotification>.Update.Set(x => x.Read, true));
        await notificationsHub.Clients.Group(contextId).ReceiveRead(ids);
    }

    public async Task Delete(List<string> ids)
    {
        ids = ids.ToList();
        var contextId = httpContextService.GetUserId();
        await notificationsContext.DeleteMany(x => x.Owner == contextId && ids.Contains(x.Id));
        await notificationsHub.Clients.Group(contextId).ReceiveClear(ids);
    }

    private async Task AddNotificationAsync(DomainNotification notification)
    {
        try
        {
            notification = notificationPrivacy.Release(notification);
            if (notification is null)
            {
                return;
            }

            notification.Message = objectIdConversionService.ConvertObjectIds(notification.Message);
            notification.Actor = objectIdConversionService.ConvertObjectIds(notification.Actor);
            notification.Subject = objectIdConversionService.ConvertObjectIds(notification.Subject);
            notification.Detail = objectIdConversionService.ConvertObjectIds(notification.Detail);
            notification.Quote = objectIdConversionService.ConvertObjectIds(notification.Quote);
            ConvertChange(notification.Change);
            var account = accountContext.GetSingle(notification.Owner);
            if (account is null || account.MembershipState == MembershipState.Discharged)
            {
                return;
            }

            await notificationsContext.Add(notification);
            await SendEmailNotification(account, EmailSubstitutions(notificationPrivacy.Release(notification)));
            SendTeamspeakNotification(account, TeamspeakMessage(notificationPrivacy.Release(notification)));
        }
        catch (Exception exception)
        {
            logger.LogError(exception);
        }
    }

    private void ConvertChange(NotificationChange change)
    {
        if (change == null)
        {
            return;
        }

        change.Unit = objectIdConversionService.ConvertObjectIds(change.Unit);
        change.Role = objectIdConversionService.ConvertObjectIds(change.Role);
        change.Rank = objectIdConversionService.ConvertObjectIds(change.Rank);
        change.Reason = objectIdConversionService.ConvertObjectIds(change.Reason);
        change.Position = objectIdConversionService.ConvertObjectIds(change.Position);
        change.Troop = objectIdConversionService.ConvertObjectIds(change.Troop);
        change.Trigger = objectIdConversionService.ConvertObjectIds(change.Trigger);
    }

    private Dictionary<string, string> EmailSubstitutions(DomainNotification notification)
    {
        if (notification is null)
        {
            return null;
        }

        var link = notification.Link is null ? null : appSettings.Value.WebLink(notification.Link);
        return appSettings.Value.Emails?.UseNewTemplates == true
            ? NotificationEmail.Substitutions(notification, link)
            : new Dictionary<string, string> { ["message"] = PlainEmailMessage(notification.Message, link) };
    }

    private static string PlainEmailMessage(string message, string link)
    {
        var encodedLink = WebUtility.HtmlEncode(link);
        return $"{WebUtility.HtmlEncode(message)}{(link is null ? "" : $"<br><a href='{encodedLink}'>{encodedLink}</a>")}";
    }

    private string TeamspeakMessage(DomainNotification notification)
    {
        if (notification is null)
        {
            return null;
        }

        var link = notification.Link is null ? null : appSettings.Value.WebLink(notification.Link);
        return $"{notification.Message}{(link is not null ? $"\n[url]{link}[/url]" : "")}";
    }

    private async Task SendEmailNotification(DomainAccount account, Dictionary<string, string> substitutions)
    {
        if (substitutions is null || NotificationsGloballyDisabled() || !account.Settings.NotificationsEmail)
        {
            return;
        }

        try
        {
            await sendTemplatedEmailCommand.ExecuteAsync(
                new SendTemplatedEmailCommandArgs(account.Email, "UKSF Notification", TemplatedEmailNames.NotificationTemplate, substitutions)
            );
        }
        catch (Exception exception)
        {
            logger.LogError(exception);
        }
    }

    private void SendTeamspeakNotification(DomainAccount account, string rawMessage)
    {
        if (rawMessage is null || NotificationsGloballyDisabled() || !account.Settings.NotificationsTeamspeak || account.TeamspeakIdentities.IsNullOrEmpty())
        {
            return;
        }

        SendTeamspeakNotification(account.TeamspeakIdentities, rawMessage);
    }

    private bool NotificationsGloballyDisabled()
    {
        return !variablesService.GetFeatureState("NOTIFICATIONS");
    }
}
