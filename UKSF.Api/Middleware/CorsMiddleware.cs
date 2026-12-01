using Microsoft.Extensions.Options;
using UKSF.Api.Core.Configuration;

namespace UKSF.Api.Middleware;

public class CorsMiddleware(IOptions<AppSettings> appSettingsOptions) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.Value is not null && context.Request.Path.Value.Contains("hub"))
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (!string.IsNullOrEmpty(origin) && IsAllowedOrigin(origin))
            {
                context.Response.Headers["Access-Control-Allow-Origin"] = origin;
                context.Response.Headers["Access-Control-Allow-Credentials"] = "true";

                if (HttpMethods.IsOptions(context.Request.Method))
                {
                    context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
                    context.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type, x-requested-with, x-signalr-user-agent";
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }
            }
        }

        await next(context);
    }

    private bool IsAllowedOrigin(string origin)
    {
        return appSettingsOptions.Value.CorsOrigins().Contains(origin, StringComparer.OrdinalIgnoreCase);
    }
}
