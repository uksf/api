using System.Text;
using AspNet.Security.OpenId;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Services;

namespace UKSF.Api.Extensions;

public static class AuthExtensions
{
    public static string TokenAudience => "uksf-audience";
    public static string TokenIssuer => "uksf-issuer";
    public static SymmetricSecurityKey SecurityKey { get; private set; }

    extension(IServiceCollection services)
    {
        public IServiceCollection AddUksfAuthentication(IConfiguration configuration)
        {
            var appSettings = new AppSettings();
            configuration.GetSection(nameof(AppSettings)).Bind(appSettings);
            SecurityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(appSettings.Secrets.TokenKey));

            services.AddAuthentication(options =>
                        {
                            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                            options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                        }
                    )
                    .AddJwtBearer(options =>
                        {
                            options.TokenValidationParameters = new TokenValidationParameters
                            {
                                RequireExpirationTime = true,
                                RequireSignedTokens = true,
                                ValidateIssuerSigningKey = true,
                                IssuerSigningKey = SecurityKey,
                                ValidateIssuer = true,
                                ValidIssuer = TokenIssuer,
                                ValidateAudience = true,
                                ValidAudience = TokenAudience,
                                ValidateLifetime = true,
                                ClockSkew = TimeSpan.Zero
                            };
                            options.Audience = TokenAudience;
                            options.ClaimsIssuer = TokenIssuer;
                            options.SaveToken = true;
                            options.Events = new JwtBearerEvents
                            {
                                OnTokenValidated = CurrentPermissionsTransformation.Validate,
                                OnAuthenticationFailed = context =>
                                {
                                    context.HttpContext.Items.Add("exception", context.Exception);

                                    return Task.CompletedTask;
                                },
                                OnMessageReceived = context =>
                                {
                                    var accessToken = context.Request.Query["access_token"];
                                    if (!string.IsNullOrEmpty(accessToken) && context.Request.Path.StartsWithSegments("/hub"))
                                    {
                                        context.Token = accessToken;
                                    }

                                    return Task.CompletedTask;
                                }
                            };
                        }
                    )
                    .AddCookie()
                    .AddSteam(options =>
                        {
                            options.ForwardAuthenticate = JwtBearerDefaults.AuthenticationScheme;
                            options.Events = new OpenIdAuthenticationEvents
                            {
                                OnAccessDenied = context =>
                                {
                                    context.Response.StatusCode = 401;
                                    return Task.CompletedTask;
                                },
                                OnTicketReceived = async context =>
                                {
                                    var id = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value.Split('/')[^1];
                                    if (id == null ||
                                        id.Length != 17 ||
                                        id.Any(x => x < '0' || x > '9') ||
                                        !SteamLinkService.TryReadReturn(context.ReturnUri, out var token))
                                    {
                                        context.Fail("Steam identity is invalid");
                                        return;
                                    }

                                    var links = context.HttpContext.RequestServices.GetRequiredService<ISteamLinkService>();
                                    var secret = SteamLinkService.ReadBrowserSecret(context.Request, token);
                                    if (!await links.Verify(token, id, secret))
                                    {
                                        context.Fail("Steam link transaction is invalid");
                                        return;
                                    }

                                    context.ReturnUri = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                                        context.ReturnUri,
                                        new Dictionary<string, string> { ["validation"] = token, ["steamid"] = id }
                                    );
                                }
                            };
                        }
                    );

            return services;
        }
    }
}
