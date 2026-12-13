using System.Security.Cryptography;
using System.Text;
using UKSF.Api.Core.Configuration;

namespace UKSF.Api.Services;

public static class FundingPayerHash
{
    public const string DevelopmentKey = "uksf-funding-payer-dev";

    public static string Key(AppSettings settings)
    {
        var configured = settings.Funding?.PayerKey;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        if (settings.Environment == "Production")
        {
            throw new InvalidOperationException(FundingConfigurationGuard.MissingPayerKey);
        }

        return DevelopmentKey;
    }

    public static string Of(string key, string payerId)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(payerId));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
