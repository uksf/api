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

        londonMonth = LondonMonth(paidAtUtc);
        return true;
    }

    public static string LondonMonth(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), London);
        return local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    private static bool TryParseUtc(string paymentDate, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(paymentDate))
        {
            return false;
        }

        var parts = paymentDate.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !TryZoneOffset(parts[^1], out var offset))
        {
            return false;
        }

        var when = string.Join(' ', parts[..^1]);
        if (!DateTime.TryParseExact(when, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var pacific))
        {
            return false;
        }

        utc = new DateTimeOffset(DateTime.SpecifyKind(pacific, DateTimeKind.Unspecified), offset).UtcDateTime;
        return true;
    }

    private static bool TryZoneOffset(string zone, out TimeSpan offset)
    {
        if (zone.Equals("PDT", StringComparison.OrdinalIgnoreCase))
        {
            offset = TimeSpan.FromHours(-7);
            return true;
        }

        if (zone.Equals("PST", StringComparison.OrdinalIgnoreCase))
        {
            offset = TimeSpan.FromHours(-8);
            return true;
        }

        offset = default;
        return false;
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
