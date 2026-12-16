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
            Math.Round(sessions.Sum(session => HoursPresent(session, playerUid)), 1),
            starts.Count == 0 ? null : starts.Max(),
            sessions.GroupBy(x => x.Map).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).Select(x => x.Key).FirstOrDefault(),
            null,
            null,
            Attendance(starts),
            new InFieldStats(
                AccuracyPercent(stats.Sum(x => x.BallisticHits), stats.Sum(x => x.BallisticShots)),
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
        var end = session.MissionEnded ?? session.LastBatchReceived;
        return session.PlayerPresence.Where(x => x.Uid == playerUid).Sum(x => Math.Max(0, ((x.Disconnected ?? end) - x.Connected).TotalHours));
    }

    private static int? AccuracyPercent(int hits, int shots) => shots == 0 ? null : (int)Math.Round(100.0 * hits / shots);

    private static List<AttendanceWeek> Attendance(IEnumerable<DateTime> starts)
    {
        return starts.Select(x => DateOnly.FromDateTime(x))
                     .Distinct()
                     .GroupBy(WeekStart)
                     .OrderBy(x => x.Key)
                     .Select(x => new AttendanceWeek(x.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x.Count()))
                     .ToList();
    }

    private static DateOnly WeekStart(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
