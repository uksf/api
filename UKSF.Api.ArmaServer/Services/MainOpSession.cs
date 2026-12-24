using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class MainOpSession
{
    private const int MinimumPlayers = 10;
    private static readonly TimeSpan WindowStart = TimeSpan.FromHours(19);
    private static readonly TimeSpan WindowEnd = TimeSpan.FromHours(22);
    private static readonly string[] TestServers = ["RC", "Dev"];
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    public static bool Is(MissionSession session)
    {
        var start = LondonTime(StartOf(session));
        var end = LondonTime(session.MissionEnded ?? session.LastEventReceived);
        var startsBeforeWindowEnds = start < start.Date + WindowEnd;
        var reachesWindow = start >= start.Date + WindowStart || end > start.Date + WindowStart;
        return start.DayOfWeek == DayOfWeek.Saturday &&
               startsBeforeWindowEnds &&
               reachesWindow &&
               !TestServers.Contains(session.Server) &&
               HasOpAttendance(session);
    }

    public static DateTime StartOf(MissionSession session) => session.MissionStarted ?? session.FirstEventReceived;

    public static DateOnly LondonDate(DateTime utc) => DateOnly.FromDateTime(LondonTime(utc));

    private static bool HasOpAttendance(MissionSession session)
    {
        var predatesPresenceRecords = session.PlayerPresence is not { Count: > 0 };
        return predatesPresenceRecords || session.PlayerPresence.Select(x => x.Uid).Distinct().Count() >= MinimumPlayers;
    }

    private static DateTime LondonTime(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), London);
}
