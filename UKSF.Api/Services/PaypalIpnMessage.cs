using System.Globalization;

namespace UKSF.Api.Services;

public static class PaypalIpnMessage
{
    public static Dictionary<string, string> Parse(string rawBody)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(rawBody))
        {
            return fields;
        }

        foreach (var pair in rawBody.Split('&'))
        {
            if (pair.Length == 0)
            {
                continue;
            }

            var split = pair.IndexOf('=');
            var key = Decode(split < 0 ? pair : pair[..split]);
            var value = Decode(split < 0 ? "" : pair[(split + 1)..]);
            if (key.Length == 0)
            {
                continue;
            }

            fields[key] = value;
        }

        return fields;
    }

    public static bool ReceiverMatches(string configured, IReadOnlyDictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return false;
        }

        fields.TryGetValue("receiver_email", out var email);
        fields.TryGetValue("receiver_id", out var id);
        return string.Equals(configured, email, StringComparison.OrdinalIgnoreCase) || string.Equals(configured, id, StringComparison.Ordinal);
    }

    public static bool TryAmount(IReadOnlyDictionary<string, string> fields, string key, out decimal amount)
    {
        amount = 0;
        return fields.TryGetValue(key, out var value) && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);
    }

    public static bool Counts(string status, string currency)
    {
        return string.Equals(currency, "GBP", StringComparison.OrdinalIgnoreCase) &&
               status is not null &&
               (status.Equals("Completed", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("Refunded", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("Reversed", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("Canceled_Reversal", StringComparison.OrdinalIgnoreCase));
    }

    private static string Decode(string value)
    {
        return Uri.UnescapeDataString(value.Replace("+", " ", StringComparison.Ordinal));
    }
}
