using System;
using System.Collections.Generic;
using System.Text.Json;
using Discord;
using Discord.WebSocket;
using FluentAssertions;
using Moq;
using UKSF.Api.Integrations.Discord.Services;
using Xunit;

namespace UKSF.Api.Integrations.Discord.Tests.Services;

public class DiscordOnlineCountServiceTests
{
    [Fact]
    public void A_fake_guild_with_mixed_presences_counts_only_non_offline_members()
    {
        var guild = new FakeGuild();
        guild.Presences.AddRange(
            [
                UserStatus.Online,
                UserStatus.Idle,
                UserStatus.DoNotDisturb,
                UserStatus.AFK,
                UserStatus.Offline,
                UserStatus.Invisible,
                UserStatus.Offline
            ]
        );
        var subject = new DiscordOnlineCountService(guild, TimeProvider.System);

        var count = subject.Get();

        count.Available.Should().BeTrue();
        count.OnlineCount.Should().Be(4);
        guild.Reads.Should().Be(1);
    }

    [Fact]
    public void A_guild_with_only_offline_members_is_available_at_zero()
    {
        var guild = new FakeGuild();
        guild.Presences.Add(UserStatus.Offline);
        guild.Presences.Add(UserStatus.Invisible);
        var subject = new DiscordOnlineCountService(guild, TimeProvider.System);

        var count = subject.Get();

        count.Available.Should().BeTrue();
        count.OnlineCount.Should().Be(0);
    }

    [Fact]
    public void The_count_stays_cached_for_60_seconds_then_refreshes()
    {
        var time = new ManualTimeProvider();
        var guild = new FakeGuild();
        guild.Presences.Add(UserStatus.Online);
        guild.Presences.Add(UserStatus.Offline);
        var subject = new DiscordOnlineCountService(guild, time);

        subject.Get().OnlineCount.Should().Be(1);

        guild.Presences.Clear();
        guild.Presences.Add(UserStatus.Online);
        guild.Presences.Add(UserStatus.Idle);
        guild.Presences.Add(UserStatus.DoNotDisturb);
        time.Advance(TimeSpan.FromSeconds(59));

        subject.Get().OnlineCount.Should().Be(1);
        guild.Reads.Should().Be(1);

        time.Advance(TimeSpan.FromSeconds(1));

        subject.Get().OnlineCount.Should().Be(3);
        guild.Reads.Should().Be(2);
    }

    [Fact]
    public void When_discord_is_off_the_count_is_unavailable()
    {
        var client = new Mock<IDiscordClientService>();
        client.Setup(x => x.IsDiscordDisabled()).Returns(true);
        var subject = new DiscordOnlineCountService(new DiscordGuildPresenceSource(client.Object), TimeProvider.System);

        var count = subject.Get();

        count.Available.Should().BeFalse();
        count.OnlineCount.Should().BeNull();
        JsonSerializer.Serialize(count, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                      .Should()
                      .Be("{\"available\":false,\"onlineCount\":null}");
        client.Verify(x => x.GetClient(), Times.Never);
        client.Verify(x => x.GetGuild(), Times.Never);
    }

    [Fact]
    public void When_discord_is_disconnected_the_count_is_unavailable()
    {
        var client = new Mock<IDiscordClientService>();
        client.Setup(x => x.IsDiscordDisabled()).Returns(false);
        using var socket = new DiscordSocketClient();
        client.Setup(x => x.GetClient()).Returns(socket);
        var subject = new DiscordOnlineCountService(new DiscordGuildPresenceSource(client.Object), TimeProvider.System);

        var count = subject.Get();

        count.Available.Should().BeFalse();
        count.OnlineCount.Should().BeNull();
        client.Verify(x => x.GetGuild(), Times.Never);
    }

    [Fact]
    public void When_the_guild_cache_cannot_be_read_the_count_is_unavailable()
    {
        var subject = new DiscordOnlineCountService(new UncachedGuild(), TimeProvider.System);

        var count = subject.Get();

        count.Available.Should().BeFalse();
        count.OnlineCount.Should().BeNull();
    }

    private sealed class FakeGuild : IDiscordGuildPresenceSource
    {
        public List<UserStatus> Presences { get; } = [];
        public int Reads { get; private set; }

        public bool TryGetPresences(out IReadOnlyList<UserStatus> presences)
        {
            Reads++;
            presences = Presences.ToArray();
            return true;
        }
    }

    private sealed class UncachedGuild : IDiscordGuildPresenceSource
    {
        public bool TryGetPresences(out IReadOnlyList<UserStatus> presences)
        {
            presences = null;
            return false;
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
        }
    }
}
