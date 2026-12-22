using System.Security.Cryptography;
using System.Text;

namespace UKSF.Api.Services;

public static class FundingPayerHash
{
    public static string Of(string key, string payerId)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(payerId));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
