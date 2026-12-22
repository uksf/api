using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public interface ISteamLinkService
{
    string CanonicalOrigin(AppSettings settings, string requestedOrigin);
    Task<SteamStart> Start(string accountId, string origin, bool application);
    Task<bool> BoundToBrowser(string token, string browserSecret);
    Task<SteamLink> FindActive(string token);
    Task<bool> Verify(string token, string steamId, string browserSecret);
    Task<bool> Consume(string token, string accountId, string steamId);
}

public sealed record SteamStart(string Token, string BrowserSecret);

public sealed record SteamLink(string ReturnOrigin, bool Application, string SteamId);

public class SteamLinkService(IMongoDatabase database, IClock clock) : ISteamLinkService
{
    public const int LifetimeMinutes = 10;

    private IMongoCollection<SteamLinkTransaction> Links => database.GetCollection<SteamLinkTransaction>("steamLinkTransactions");

    public string CanonicalOrigin(AppSettings settings, string requestedOrigin)
    {
        var allowed = WebOrigin.CanonicaliseAll(new[] { settings.WebUrl }.Concat(settings.Web?.AllowedOrigins ?? [])).ToHashSet(StringComparer.Ordinal);
        return WebOrigin.TryCanonicalise(requestedOrigin, out var origin) && allowed.Contains(origin) ? origin : null;
    }

    public async Task<SteamStart> Start(string accountId, string origin, bool application)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var secret = RandomNumberGenerator.GetBytes(32);
        await Links.InsertOneAsync(
            new SteamLinkTransaction
            {
                Id = token,
                AccountId = accountId,
                ReturnOrigin = origin,
                Application = application,
                BrowserHash = Hash(secret),
                ExpiresAt = Expires()
            }
        );
        return new SteamStart(token, WebEncoders.Base64UrlEncode(secret));
    }

    public Task<bool> BoundToBrowser(string token, string browserSecret)
    {
        return MatchesBrowser(token, browserSecret);
    }

    public static string BrowserCookieName(string token) => "steam-browser-" + token;

    public static void IssueBrowserCookie(HttpResponse response, string token, string secret)
    {
        response.Cookies.Append(
            BrowserCookieName(token),
            secret,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = response.HttpContext.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromMinutes(LifetimeMinutes),
                IsEssential = true
            }
        );
    }

    public static string ReadBrowserSecret(HttpRequest request, string token)
    {
        request.Cookies.TryGetValue(BrowserCookieName(token), out var secret);
        return secret;
    }

    public async Task<SteamLink> FindActive(string token)
    {
        var link = await Active(token);
        return link is null ? null : new SteamLink(link.ReturnOrigin, link.Application, link.SteamId);
    }

    public async Task<bool> Verify(string token, string steamId, string browserSecret)
    {
        if (!Opaque(token) || !TryHash(browserSecret, out var hash))
        {
            return false;
        }

        var updated = await Links.FindOneAndUpdateAsync(
            Builders<SteamLinkTransaction>.Filter.And(
                Builders<SteamLinkTransaction>.Filter.Eq(x => x.Id, token),
                Builders<SteamLinkTransaction>.Filter.Eq(x => x.BrowserHash, hash),
                Builders<SteamLinkTransaction>.Filter.Gt(x => x.ExpiresAt, Now()),
                Builders<SteamLinkTransaction>.Filter.Or(
                    Builders<SteamLinkTransaction>.Filter.Eq(x => x.SteamId, null),
                    Builders<SteamLinkTransaction>.Filter.Eq(x => x.SteamId, steamId)
                )
            ),
            Builders<SteamLinkTransaction>.Update.Set(x => x.SteamId, steamId),
            new FindOneAndUpdateOptions<SteamLinkTransaction> { ReturnDocument = ReturnDocument.After }
        );
        return updated is not null;
    }

    public async Task<bool> Consume(string token, string accountId, string steamId)
    {
        if (!Opaque(token) || string.IsNullOrEmpty(accountId) || string.IsNullOrEmpty(steamId))
        {
            return false;
        }

        var taken = await Links.FindOneAndDeleteAsync(
            Builders<SteamLinkTransaction>.Filter.And(
                Builders<SteamLinkTransaction>.Filter.Eq(x => x.Id, token),
                Builders<SteamLinkTransaction>.Filter.Eq(x => x.AccountId, accountId),
                Builders<SteamLinkTransaction>.Filter.Eq(x => x.SteamId, steamId),
                Builders<SteamLinkTransaction>.Filter.Gt(x => x.ExpiresAt, Now())
            )
        );
        return taken is not null;
    }

    public static bool TryReadReturn(string returnUri, out string token)
    {
        token = null;
        if (!Uri.TryCreate(returnUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 && parts[0] == "steamconnection" && parts[1] == "success")
        {
            token = parts[2];
            return Opaque(token);
        }

        if (parts.Length == 4 && parts[0] == "steamconnection" && parts[1] == "success" && parts[2] == "application")
        {
            token = parts[3];
            return Opaque(token);
        }

        return false;
    }

    private async Task<bool> MatchesBrowser(string token, string browserSecret)
    {
        if (!Opaque(token) || !TryHash(browserSecret, out var hash))
        {
            return false;
        }

        var link = await Links.Find(
                                  Builders<SteamLinkTransaction>.Filter.And(
                                      Builders<SteamLinkTransaction>.Filter.Eq(x => x.Id, token),
                                      Builders<SteamLinkTransaction>.Filter.Eq(x => x.BrowserHash, hash),
                                      Builders<SteamLinkTransaction>.Filter.Gt(x => x.ExpiresAt, Now())
                                  )
                              )
                              .FirstOrDefaultAsync();
        return link is not null;
    }

    private async Task<SteamLinkTransaction> Active(string token)
    {
        if (!Opaque(token))
        {
            return null;
        }

        var link = await Links.Find(x => x.Id == token).FirstOrDefaultAsync();
        return link is null || link.ExpiresAt <= Now() ? null : link;
    }

    private DateTime Expires() => Now().AddMinutes(LifetimeMinutes);

    private DateTime Now() => DateTime.SpecifyKind(clock.UtcNow(), DateTimeKind.Utc);

    private static bool Opaque(string token) => !string.IsNullOrEmpty(token) && token.Length <= 100;

    private static bool TryHash(string secret, out string hash)
    {
        hash = null;
        if (string.IsNullOrEmpty(secret))
        {
            return false;
        }

        try
        {
            var bytes = WebEncoders.Base64UrlDecode(secret);
            if (bytes.Length != 32)
            {
                return false;
            }

            hash = Hash(bytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Hash(byte[] secret) => WebEncoders.Base64UrlEncode(SHA256.HashData(secret));

    private sealed class SteamLinkTransaction
    {
        [BsonId]
        public string Id { get; set; }

        public string AccountId { get; set; }
        public string ReturnOrigin { get; set; }
        public bool Application { get; set; }
        public string BrowserHash { get; set; }
        public string SteamId { get; set; }
        public DateTime ExpiresAt { get; set; }
    }
}
