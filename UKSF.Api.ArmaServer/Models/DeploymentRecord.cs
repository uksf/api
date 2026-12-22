namespace UKSF.Api.ArmaServer.Models;

public record AttendanceWeek(string Week, int Nights);

public record InFieldStats(int? AccuracyPercent, double OnFootMetres, double? FlownMetres, int TimesWounded, int TimesUnconscious, int ExplosivesPlaced);

public record DeploymentRecord(
    int Operations,
    double? FieldHours,
    DateTime? LastDeployed,
    string MostPlayedMap,
    string MostPlayedCampaign,
    List<string> Campaigns,
    List<AttendanceWeek> Attendance,
    InFieldStats InField
);
