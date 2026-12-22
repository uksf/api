namespace UKSF.Api.ArmaServer.Models;

public enum GameServerStopResult
{
    Sent,
    NotRunning,
    NotSent
}

public sealed record GameServerStopOutcome(GameServerStopResult Result, string Reason = null)
{
    public static readonly GameServerStopOutcome Sent = new(GameServerStopResult.Sent);
    public static readonly GameServerStopOutcome NotRunning = new(GameServerStopResult.NotRunning);

    public static GameServerStopOutcome NotSent(string reason) => new(GameServerStopResult.NotSent, reason);
}
