using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.Services;

public class ConnectOriginStore(TimeProvider clock, int capacity = 10_000)
{
    public const int MaxStartsPerAddress = 32;

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, Entry> _transactions = new();

    public string Start(HttpContext context, AppSettings settings, string provider, string requestedOrigin)
    {
        var allowed = Allowlist(settings);
        var accepted = WebOrigin.TryCanonicalise(requestedOrigin, out var requested) && allowed.Contains(requested);
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            foreach (var (key, value) in _transactions)
            {
                if (value.Expires <= now)
                {
                    _transactions.TryRemove(key, out _);
                }
            }

            if (accepted)
            {
                var address = context.Connection.RemoteIpAddress?.ToString() ?? "";
                var fromAddress = 0;
                foreach (var value in _transactions.Values)
                {
                    if (value.Address == address)
                    {
                        fromAddress++;
                    }
                }

                if (fromAddress >= MaxStartsPerAddress || _transactions.Count >= capacity)
                {
                    throw new UksfException("Too many connection requests, please try again shortly", 429);
                }

                _transactions[token] = new Entry(requested, provider, address, now.AddMinutes(10));
            }
        }

        context.Response.Cookies.Append($"connect-{token}", token, PersistentCookie(context));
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
            return Fallback(settings);
        }

        context.Response.Cookies.Delete($"connect-{token}", Cookie(context));
        return transaction.Origin;
    }

    private static HashSet<string> Allowlist(AppSettings settings)
    {
        return WebOrigin.CanonicaliseAll(new[] { settings.WebUrl }.Concat(settings.Web.AllowedOrigins)).ToHashSet(StringComparer.Ordinal);
    }

    private static string Fallback(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.WebUrl))
        {
            return settings.RedirectUrl;
        }

        if (!WebOrigin.TryCanonicalise(settings.WebUrl, out var origin))
        {
            throw new InvalidOperationException($"Invalid web origin '{settings.WebUrl}'.");
        }

        return origin;
    }

    private static CookieOptions Cookie(HttpContext context)
    {
        return new CookieOptions
        {
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        };
    }

    private static CookieOptions PersistentCookie(HttpContext context)
    {
        var options = Cookie(context);
        options.HttpOnly = true;
        options.MaxAge = TimeSpan.FromMinutes(10);
        return options;
    }

    private sealed record Entry(string Origin, string Provider, string Address, DateTimeOffset Expires);
}
