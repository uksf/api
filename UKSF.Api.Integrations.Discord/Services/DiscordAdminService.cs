using Discord;
using Discord.Rest;
using Discord.WebSocket;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Integrations.Discord.Models;

namespace UKSF.Api.Integrations.Discord.Services;

public interface IDiscordAdminService : IDiscordService;

public class DiscordAdminService(
    IDiscordClientService discordClientService,
    IHttpContextService httpContextService,
    IVariablesService variablesService,
    IAccountContext accountContext,
    IDisplayNameService displayNameService,
    IEventBus eventBus,
    IUksfLogger logger
) : DiscordBaseService(discordClientService, accountContext, httpContextService, variablesService, logger), IDiscordAdminService
{
    public void Activate()
    {
        var client = GetClient();
        client.UserJoined += ClientOnUserJoined;
        client.UserLeft += ClientOnUserLeft;
        client.UserBanned += ClientOnUserBanned;
        client.UserUnbanned += ClientOnUserUnbanned;
        client.MessageDeleted += ClientOnMessageDeleted;
        client.MessagesBulkDeleted += ClientOnMessagesBulkDeleted;
    }

    public Task CreateCommands()
    {
        return Task.CompletedTask;
    }

    private Task ClientOnUserJoined(SocketGuildUser user)
    {
        return WrapAdminEventTask(() =>
            {
                var name = GetUserNickname(user);
                var connectedAccountMessage = GetConnectedAccountMessageFromUserId(user.Id);
                logger.LogDiscordEvent(DiscordUserEventType.Joined, user.Id.ToString(), name, string.Empty, name, $"Joined {connectedAccountMessage}");
                return Task.CompletedTask;
            }
        );
    }

    private Task ClientOnUserLeft(SocketGuild _, SocketUser user)
    {
        return WrapAdminEventTask(() =>
            {
                var account = GetAccountForDiscordUser(user.Id);
                var connectedAccountMessage = GetConnectedAccountMessage(account);
                logger.LogDiscordEvent(
                    DiscordUserEventType.Left,
                    user.Id.ToString(),
                    user.Username,
                    string.Empty,
                    user.Username,
                    $"Left {connectedAccountMessage}"
                );
                if (account is not null)
                {
                    eventBus.Send(new DiscordEventData(DiscordUserEventType.Left, account.Id), nameof(DiscordAdminService));
                }

                return Task.CompletedTask;
            }
        );
    }

    private Task ClientOnUserBanned(SocketUser user, SocketGuild _)
    {
        return WrapAdminEventTask(async () =>
            {
                var connectedAccountMessage = GetConnectedAccountMessageFromUserId(user.Id);
                var instigatorId = await GetAuditLogInstigator<BanAuditLogData>(ActionType.Ban, data => data.Target.Id == user.Id);
                var guild = GetGuild();
                var instigatorName = GetUserNickname(guild.GetUser(instigatorId));
                logger.LogDiscordEvent(
                    DiscordUserEventType.Banned,
                    instigatorId.ToString(),
                    instigatorName,
                    string.Empty,
                    user.Username,
                    $"Banned {connectedAccountMessage}"
                );
            }
        );
    }

    private Task ClientOnUserUnbanned(SocketUser user, SocketGuild _)
    {
        return WrapAdminEventTask(async () =>
            {
                var connectedAccountMessage = GetConnectedAccountMessageFromUserId(user.Id);
                var instigatorId = await GetAuditLogInstigator<UnbanAuditLogData>(ActionType.Unban, data => data.Target.Id == user.Id);
                var guild = GetGuild();
                var instigatorName = GetUserNickname(guild.GetUser(instigatorId));
                logger.LogDiscordEvent(
                    DiscordUserEventType.Unbanned,
                    instigatorId.ToString(),
                    instigatorName,
                    string.Empty,
                    user.Username,
                    $"Unbanned {connectedAccountMessage}"
                );
            }
        );
    }

    private Task ClientOnMessageDeleted(Cacheable<IMessage, ulong> cacheable, Cacheable<IMessageChannel, ulong> cachedChannel)
    {
        return WrapAdminEventTask(async () =>
            {
                var channel = await cachedChannel.GetOrDownloadAsync();
                var result = await GetDeletedMessageDetails(cacheable, channel);
                switch (result.InstigatorId)
                {
                    case ulong.MaxValue: return;
                    case 0:
                        logger.LogDiscordEvent(
                            DiscordUserEventType.Message_Deleted,
                            "0",
                            "NO INSTIGATOR",
                            channel.Name,
                            string.Empty,
                            $"Irretrievable message {cacheable.Id} deleted"
                        );
                        return;
                    default:
                        logger.LogDiscordEvent(
                            DiscordUserEventType.Message_Deleted,
                            result.InstigatorId.ToString(),
                            result.InstigatorName,
                            channel.Name,
                            result.Name,
                            result.Message
                        ); break;
                }
            }
        );
    }

    private Task ClientOnMessagesBulkDeleted(IReadOnlyCollection<Cacheable<IMessage, ulong>> cacheables, Cacheable<IMessageChannel, ulong> cachedChannel)
    {
        return WrapAdminEventTask(async () =>
            {
                var irretrievableMessageCount = 0;
                List<DiscordDeletedMessageResult> messages = new();
                var channel = await cachedChannel.GetOrDownloadAsync();

                foreach (var cacheable in cacheables)
                {
                    var result = await GetDeletedMessageDetails(cacheable, channel);
                    switch (result.InstigatorId)
                    {
                        case ulong.MaxValue: continue;
                        case 0:
                            irretrievableMessageCount++;
                            continue;
                        default: messages.Add(result); break;
                    }
                }

                if (irretrievableMessageCount > 0)
                {
                    logger.LogDiscordEvent(
                        DiscordUserEventType.Message_Deleted,
                        "0",
                        "NO INSTIGATOR",
                        channel.Name,
                        string.Empty,
                        $"{irretrievableMessageCount} irretrievable messages deleted"
                    );
                }

                var groupedMessages = messages.GroupBy(x => x.Name);
                foreach (var groupedMessage in groupedMessages)
                {
                    foreach (var result in groupedMessage)
                    {
                        logger.LogDiscordEvent(
                            DiscordUserEventType.Message_Deleted,
                            result.InstigatorId.ToString(),
                            result.InstigatorName,
                            channel.Name,
                            result.Name,
                            result.Message
                        );
                    }
                }
            }
        );
    }

    private string GetConnectedAccountMessageFromUserId(ulong userId)
    {
        var account = GetAccountForDiscordUser(userId);
        return GetConnectedAccountMessage(account);
    }

    private string GetConnectedAccountMessage(DomainAccount account)
    {
        return account == null
            ? "(No connected account)"
            : $"(Connected account - {account.Id}, {displayNameService.GetDisplayName(account)}, {account.MembershipState.ToString()})";
    }

    private async Task<ulong> GetAuditLogInstigator<TData>(ActionType actionType, Func<TData, bool> predicate) where TData : class, IAuditLogData
    {
        var guild = GetGuild();
        await foreach (var auditLogs in guild.GetAuditLogsAsync(10, RequestOptions.Default, null, null, actionType))
        {
            var match = auditLogs.FirstOrDefault(x => x.Data is TData data && predicate(data));
            if (match is not null)
            {
                return match.User.Id;
            }
        }

        return 0;
    }

    private async Task<DiscordDeletedMessageResult> GetDeletedMessageDetails(Cacheable<IMessage, ulong> cacheable, IMessageChannel channel)
    {
        var message = await cacheable.GetOrDownloadAsync();
        if (message == null)
        {
            return new DiscordDeletedMessageResult(0, null, null, null);
        }

        var userId = message.Author.Id;
        var instigatorId = await GetAuditLogInstigator<MessageDeleteAuditLogData>(
            ActionType.MessageDeleted,
            data => data.ChannelId == channel.Id && data.Target.Id == userId
        );
        if (instigatorId == 0 || instigatorId == userId)
        {
            return new DiscordDeletedMessageResult(ulong.MaxValue, null, null, null);
        }

        var guild = GetGuild();
        var name = message.Author is SocketGuildUser user ? GetUserNickname(user) : GetUserNickname(guild.GetUser(userId));
        var instigatorName = GetUserNickname(guild.GetUser(instigatorId));
        var messageString = message.Content;

        return new DiscordDeletedMessageResult(instigatorId, instigatorName, name, messageString);
    }
}
