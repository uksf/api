using System.Text.RegularExpressions;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.Services;

public static class FeedbackCaptureText
{
    private static readonly Regex Bearer = new(@"Bearer\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Jwt = new(@"eyJ[A-Za-z0-9_-]{10,}", RegexOptions.CultureInvariant);

    public static string Bound(string value, int max, string field)
    {
        if (value.Length > max)
        {
            throw new BadRequestException($"{field} exceeds {max} characters");
        }

        return value;
    }

    public static string BoundAndRedact(string value, int max, string field)
    {
        var redacted = Jwt.Replace(Bearer.Replace(Bound(value, max, field), "Bearer [redacted]"), "[redacted]");
        return redacted.Length > max ? redacted[..max] : redacted;
    }

    public static string Optional(string value, int max, string field)
    {
        return string.IsNullOrEmpty(value) ? null : Bound(value, max, field);
    }
}
