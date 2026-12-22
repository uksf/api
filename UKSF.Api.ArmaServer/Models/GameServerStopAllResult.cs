namespace UKSF.Api.ArmaServer.Models;

public sealed record GameServerStopAllResult(IReadOnlyList<GameServerStopAllStopped> Stopped, IReadOnlyList<GameServerStopAllRefused> NotStopped);

public sealed record GameServerStopAllStopped(string Id, string Name);

public sealed record GameServerStopAllRefused(string Id, string Name, string Reason);
