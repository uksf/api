using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class MissionAoBounds
{
    public const double MaxWorldSize = 163_840;

    public static bool IsValid(MissionAo ao)
    {
        var limit = ao.WorldSize ?? MaxWorldSize;
        return limit is > 0 and <= MaxWorldSize && IsInside(ao.X, limit) && IsInside(ao.Y, limit) && (ao.Radius is not { } radius || IsInside(radius, limit));
    }

    public static bool IsInside(double value, double limit) => double.IsFinite(value) && value >= 0 && value <= limit;
}
