using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.Services;

public class ConnectOriginStore(TimeProvider clock, int capacity = 10_000)
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, (string Origin, string Provider, DateTimeOffset Expires)> _transactions = new();

    public string Start(HttpContext context, AppSettings settings, string provider, string requestedOrigin)
    {
        var origin = new[] { settings.WebUrl }.Concat(settings.Web.AllowedOrigins)
                                              .Where(value => !string.IsNullOrWhiteSpace(value))
                                              .Select(value => value.TrimEnd('/'))
                                              .FirstOrDefault(value => string.Equals(value, requestedOrigin, StringComparison.OrdinalIgnoreCase)) ??
                     settings.WebUrl.TrimEnd('/');
        var now = clock.GetUtcNow();
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            if (_transactions.Count >= capacity)
            {
                foreach (var (key, value) in _transactions)
                {
                    if (value.Expires <= now)
                    {
                        _transactions.TryRemove(key, out _);
                    }
                }

                if (_transactions.Count >= capacity)
                {
                    throw new UksfException("Too many connection requests, please try again shortly", 429);
                }
            }

            _transactions[token] = (origin, provider, now.AddMinutes(10));
        }

        context.Response.Cookies.Append(
            $"connect-{token}",
            token,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                MaxAge = TimeSpan.FromMinutes(10),
                Path = "/"
            }
        );
        return token;
    }

    public string Take(HttpContext context, AppSettings settings, string provider, string token)
    {
        if (string.IsNullOrEmpty(token) ||
            token.Length > 100 ||
            !context.Request.Cookies.TryGetValue($"connect-{token}", out var cookie) ||
            cookie != token ||
            !_transactions.TryRemove(token, out var transaction) ||
            transaction.Expires <= clock.GetUtcNow() ||
            transaction.Provider != provider)
        {
            return settings.WebUrl.TrimEnd('/');
        }

        context.Response.Cookies.Delete($"connect-{token}", new CookieOptions { Path = "/" });
        return transaction.Origin;
    }
}
