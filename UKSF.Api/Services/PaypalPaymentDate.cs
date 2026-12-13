using System.Globalization;

namespace UKSF.Api.Services;

public static class PaypalPaymentDate
{
    private static readonly string[] Formats = ["HH:mm:ss MMM d, yyyy", "HH:mm:ss MMM dd, yyyy"];
    private static readonly TimeZoneInfo London = FindLondon();

    public static bool TryGetLondonMonth(string paymentDate, out string londonMonth, out DateTime paidAtUtc)
    {
        londonMonth = null;
        paidAtUtc = default;
        if (!TryParseUtc(paymentDate, out paidAtUtc))
        {
            return false;
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(paidAtUtc, DateTimeKind.Utc), London);
        londonMonth = local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryParseUtc(string paymentDate, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(paymentDate))
        {
            return false;
        }

        var trimmed = paymentDate.Trim();
        var zone = trimmed.EndsWith("PDT", StringComparison.Ordinal) ? "PDT" :
            trimmed.EndsWith("PST", StringComparison.Ordinal)        ? "PST" : null;
        if (zone is null || trimmed.Length < 5)
        {
            return false;
        }

        var when = trimmed[..^3].Trim();
        if (!DateTime.TryParseExact(when, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var pacific))
        {
            return false;
        }

        var offset = zone == "PDT" ? TimeSpan.FromHours(-7) : TimeSpan.FromHours(-8);
        utc = new DateTimeOffset(DateTime.SpecifyKind(pacific, DateTimeKind.Unspecified), offset).UtcDateTime;
        return true;
    }

    private static TimeZoneInfo FindLondon()
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById("Europe/London", out var london))
        {
            return london;
        }

        return TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
    }
}
