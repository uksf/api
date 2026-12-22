namespace UKSF.Api.Integrations.Discord.Models;

public sealed class DiscordOnlineCount
{
    public bool Available { get; init; }
    public int? OnlineCount { get; init; }
}
