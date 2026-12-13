using Discord;
using Discord.WebSocket;
using UKSF.Api.Integrations.Discord.Models;

namespace UKSF.Api.Integrations.Discord.Services;

public interface IDiscordGuildPresenceSource
{
    bool TryGetPresences(out IReadOnlyList<UserStatus> presences);
}

public interface IDiscordOnlineCountService
{
    DiscordOnlineCount Get();
}

public sealed class DiscordOnlineCountService(IDiscordGuildPresenceSource presenceSource, TimeProvider timeProvider) : IDiscordOnlineCountService
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);
    private readonly object _gate = new();
    private DiscordOnlineCount _cached;
    private DateTimeOffset _cachedAt;

    public DiscordOnlineCount Get()
    {
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            if (_cached is not null && now - _cachedAt < CacheFor)
            {
                return _cached;
            }

            _cached = Read();
            _cachedAt = now;
            return _cached;
        }
    }

    private static int CountOnline(IReadOnlyList<UserStatus> presences)
    {
        var online = 0;
        foreach (var status in presences)
        {
            if (status is UserStatus.Online or UserStatus.Idle or UserStatus.AFK or UserStatus.DoNotDisturb)
            {
                online++;
            }
        }

        return online;
    }

    private DiscordOnlineCount Read()
    {
        if (!presenceSource.TryGetPresences(out var presences))
        {
            return new DiscordOnlineCount { Available = false, OnlineCount = null };
        }

        return new DiscordOnlineCount { Available = true, OnlineCount = CountOnline(presences) };
    }
}

public sealed class DiscordGuildPresenceSource(IDiscordClientService discordClientService) : IDiscordGuildPresenceSource
{
    public bool TryGetPresences(out IReadOnlyList<UserStatus> presences)
    {
        presences = null;
        if (discordClientService.IsDiscordDisabled())
        {
            return false;
        }

        var client = discordClientService.GetClient();
        if (client is null || client.ConnectionState != ConnectionState.Connected)
        {
            return false;
        }

        var guild = discordClientService.GetGuild();
        if (guild is null)
        {
            return false;
        }

        presences = guild.Users.Select(user => user.Status).ToArray();
        return true;
    }
}
