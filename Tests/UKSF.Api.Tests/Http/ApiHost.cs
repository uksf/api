using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using EphemeralMongo;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Converters;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Services;
using UKSF.Api.Extensions;
using UKSF.Api.Filters;
using UKSF.Api.Services;
using UKSF.Api.Middleware;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.Tests.Http;

public sealed class ApiHost : IAsyncDisposable
{
    private const string TokenKey = "test-key-that-is-definitely-long-enough-for-hmac-sha-256-algorithm-minimum-128-bits!";
    private readonly ConcurrentQueue<(string Name, string Target, bool IdBatch, BsonDocument Command)> _commands;
    private readonly IMongoRunner _runner;
    private WebApplication _app;

    private ApiHost(IMongoRunner runner, IMongoDatabase database, ConcurrentQueue<(string Name, string Target, bool IdBatch, BsonDocument Command)> commands)
    {
        _runner = runner;
        Database = database;
        _commands = commands;
    }

    public IMongoDatabase Database { get; }

    public IServiceProvider Services => _app.Services;

    public static async Task<ApiHost> Start(Action<IServiceCollection> configure = null, bool memoryCache = false)
    {
        var runner = TestMongo.Start();
        ConcurrentQueue<(string Name, string Target, bool IdBatch, BsonDocument Command)> commands = new();
        var settings = MongoClientSettings.FromConnectionString(runner.ConnectionString);
        settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(x => commands.Enqueue(Describe(x)));
        var database = new MongoClient(settings).GetDatabase($"api-{ObjectId.GenerateNewId()}");
        var host = new ApiHost(runner, database, commands);
        await host.Build(configure, memoryCache);
        return host;
    }

    private async Task Build(Action<IServiceCollection> configure, bool memoryCache)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["AppSettings:Secrets:TokenKey"] = TokenKey });
        builder.Services.AddUksfAuthentication(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();

        Mock<IVariablesService> variables = new();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(memoryCache);
        builder.Services.AddSingleton(variables.Object);
        builder.Services.AddSingleton(Database);
        builder.Services.AddSingleton<IMongoCollectionFactory, MongoCollectionFactory>();
        builder.Services.AddSingleton(new Mock<IEventBus>().Object);
        builder.Services.AddSingleton(new Mock<IUksfLogger>().Object);
        builder.Services.AddSingleton<IClock, Clock>();
        builder.Services.AddSingleton<ISteamLinkService, SteamLinkService>();
        builder.Services.AddSingleton<IAccountContext, AccountContext>();
        builder.Services.AddSingleton<IRanksContext, RanksContext>();
        builder.Services.AddSingleton<IDisplayNameService, DisplayNameService>();
        builder.Services.AddScoped<IHttpContextService, HttpContextService>();
        builder.Services.AddSingleton<IExceptionHandler, ExceptionHandler>();
        builder.Services.AddTransient<ExceptionMiddleware>();
        configure?.Invoke(builder.Services);
        if (!builder.Services.Any(service => service.ServiceType == typeof(UKSF.Api.Services.IPermissionsService)))
        {
            builder.Services.UseSignedFixtureRoles();
        }

        builder.Services.AddControllers(options => options.Filters.Add<ValidateModelStateFilter>())
               .AddApplicationPart(typeof(CommandRequestsHistoryController).Assembly)
               .AddApplicationPart(typeof(ResourcesController).Assembly)
               .AddJsonOptions(options =>
                   {
                       options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                       options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
                       options.JsonSerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
                       options.JsonSerializerOptions.Converters.Add(new InferredTypeConverter());
                   }
               );

        _app = builder.Build();
        _app.UseMiddleware<ExceptionMiddleware>();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
    }

    public static void Replace<TService>(IServiceCollection services, TService implementation) where TService : class
    {
        services.RemoveAll<TService>();
        services.AddSingleton(implementation);
    }

    public HttpClient Anonymous()
    {
        return _app.GetTestClient();
    }

    public HttpClient As(string accountId, params string[] roles)
    {
        return WithClaims(accountId, roles.Select(role => new Claim(ClaimTypes.Role, role)));
    }

    public HttpClient AsImpersonated(string accountId, string impersonatorId)
    {
        return WithClaims(accountId, [new Claim(UksfClaimTypes.ImpersonatingUserId, impersonatorId)]);
    }

    private HttpClient WithClaims(string accountId, IEnumerable<Claim> extraClaims)
    {
        var client = _app.GetTestClient();
        List<Claim> claims = [new(ClaimTypes.Sid, accountId), new(ClaimTypes.NameIdentifier, accountId), new(ClaimTypes.Email, $"{accountId}@test")];
        claims.AddRange(extraClaims);
        var token = new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                AuthExtensions.TokenIssuer,
                AuthExtensions.TokenAudience,
                claims,
                DateTime.UtcNow,
                DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(AuthExtensions.SecurityKey, SecurityAlgorithms.HmacSha256)
            )
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static (string Name, string Target, bool IdBatch, BsonDocument Command) Describe(CommandStartedEvent started)
    {
        var command = BsonDocument.Parse(started.Command.ToJson());
        var target = command.TryGetValue(started.CommandName, out var value) && value.IsString ? value.AsString : null;
        var idBatch = command.TryGetValue("filter", out var filter) &&
                      filter.IsBsonDocument &&
                      filter.AsBsonDocument.TryGetValue("_id", out var id) &&
                      id.IsBsonDocument &&
                      id.AsBsonDocument.Contains("$in");
        return (started.CommandName, target, idBatch, command);
    }

    public void ClearCommands()
    {
        _commands.Clear();
    }

    public int CommandCount(string commandName, string collection)
    {
        return _commands.Count(x => x.Name == commandName && x.Target == collection);
    }

    public BsonDocument LastCommand(string commandName, string collection)
    {
        return _commands.Last(x => x.Name == commandName && x.Target == collection).Command;
    }

    public int IdBatchReads(string collection)
    {
        return _commands.Count(x => x.Name == "find" && x.Target == collection && x.IdBatch);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        _runner.Dispose();
    }
}
