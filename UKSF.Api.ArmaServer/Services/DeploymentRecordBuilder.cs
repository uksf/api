using System.Globalization;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class DeploymentRecordBuilder
{
    public static DeploymentRecord Build(string playerUid, IReadOnlyCollection<PlayerMissionStats> stats, IReadOnlyCollection<MissionSession> sessions)
    {
        var starts = sessions.Select(StartOf).ToList();
        return new DeploymentRecord(
            stats.Count,
            stats.Count != sessions.Count ||
            sessions.Any(session => session.PlayerPresence == null ||
                                    !session.PlayerPresence.Any(x => x.Uid == playerUid) ||
                                    (session.MissionEnded ?? session.LastBatchReceived) < StartOf(session)
            )
                ? null
                : Math.Round(sessions.Sum(session => HoursPresent(session, playerUid)), 1),
            starts.Count == 0 ? null : starts.Max(),
            sessions.GroupBy(x => x.Map).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).Select(x => x.Key).FirstOrDefault(),
            null,
            null,
            Attendance(starts),
            new InFieldStats(
                null,
                stats.Sum(x => x.DistanceOnFoot),
                null,
                stats.Sum(x => x.TimesWounded),
                stats.Sum(x => x.TimesUnconscious),
                stats.Sum(x => x.ExplosivesPlaced)
            )
        );
    }

    private static DateTime StartOf(MissionSession session) => session.MissionStarted ?? session.FirstBatchReceived;

    private static double HoursPresent(MissionSession session, string playerUid)
    {
        var start = StartOf(session);
        var end = session.MissionEnded ?? session.LastBatchReceived;
        var intervals = session.PlayerPresence.Where(x => x.Uid == playerUid)
                               .Select(x => (Start: x.Connected > start ? x.Connected : start,
                                             End: (x.Disconnected ?? end) < end ? (x.Disconnected ?? end) : end)
                               )
                               .Where(x => x.End > x.Start)
                               .OrderBy(x => x.Start);
        var lastEnd = start;
        var hours = 0.0;
        foreach (var interval in intervals)
        {
            var intervalStart = interval.Start > lastEnd ? interval.Start : lastEnd;
            if (interval.End > intervalStart)
            {
                hours += (interval.End - intervalStart).TotalHours;
                lastEnd = interval.End;
            }
        }

        return hours;
    }

    private static List<AttendanceWeek> Attendance(IEnumerable<DateTime> starts)
    {
        var london = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
        return starts.Select(x => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(x, DateTimeKind.Utc), london)))
                     .Distinct()
                     .GroupBy(WeekStart)
                     .OrderBy(x => x.Key)
                     .Select(x => new AttendanceWeek(x.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x.Count()))
                     .ToList();
    }

    private static DateOnly WeekStart(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
