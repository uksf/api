using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Converters;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Filters;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class GameServersHttpHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private GameServersHttpHost(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public static async Task<GameServersHttpHost> Start(IGameServersService servers, IGameServerProcessManager processes)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(RoleHeaderHandler.SchemeName)
               .AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>(RoleHeaderHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(servers);
        builder.Services.AddSingleton(processes);
        builder.Services.AddSingleton(Mock.Of<IMissionsService>());
        builder.Services.AddSingleton(Mock.Of<IRptLogService>());
        builder.Services.AddSingleton(Mock.Of<IUksfLogger>());
        builder.Services.AddSingleton(Mock.Of<IHttpContextService>());
        builder.Services.AddSingleton(Mock.Of<IGameServerLaunchService>());
        builder.Services.AddSingleton(Mock.Of<IMissionFileAoService>());
        builder.Services.AddControllers(options => options.Filters.Add<ValidateModelStateFilter>())
               .AddJsonOptions(options =>
                   {
                       options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                       options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
                       options.JsonSerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
                       options.JsonSerializerOptions.Converters.Add(new InferredTypeConverter());
                   }
               )
               .AddApplicationPart(typeof(GameServersController).Assembly);
        var app = builder.Build();
        app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (UksfException exception)
                {
                    context.Response.StatusCode = exception.StatusCode;
                    await context.Response.WriteAsync(exception.Message);
                }
            }
        );
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return new GameServersHttpHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }
}
