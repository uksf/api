using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Controllers;
using Xunit;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class TelemetryHttpTests : IAsyncLifetime
{
    private readonly TempDirectory _temp = new("telemetry-http");

    private string Root => _temp.Combine("archive");
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string> { ["Telemetry:StorageRoot"] = Root, ["Telemetry:StateRoot"] = _temp.Combine("state") }
        );
        builder.Services.AddSingleton<ITelemetryIndex, TelemetryMemoryIndex>();
        builder.Services.AddSingleton<TelemetryService>();
        builder.Services.AddControllers().AddApplicationPart(typeof(TelemetryController).Assembly);
        _app = builder.Build();
        _app.Services.GetRequiredService<TelemetryService>().Start([]);
        _app.Use(async (context, next) =>
            {
                context.Connection.RemoteIpAddress = context.Request.Headers.ContainsKey("Test-Remote") ? IPAddress.Parse("198.51.100.1") : IPAddress.Loopback;
                await next();
            }
        );
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    [Fact]
    public async Task HttpRoutes_EnforceLocalTokenIssuanceAndReturnExactReceipts()
    {
        using var denied = new HttpRequestMessage(HttpMethod.Post, "/telemetry/runs/run/producers");
        denied.Headers.Add("Test-Remote", "1");
        denied.Content = new StringContent("{\"producerId\":7}", Encoding.UTF8, "application/json");
        (await _client.SendAsync(denied)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var issued = await _client.PostAsync("/telemetry/runs/run/producers", new StringContent("{\"producerId\":7}", Encoding.UTF8, "application/json"));
        issued.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = JsonDocument.Parse(await issued.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
        var body = TestSegments.Sealed("run", 7, 1, "row");
        var hash = TestSegments.Hash(body);
        using var request = new HttpRequestMessage(HttpMethod.Put, "/telemetry/runs/run/producers/7/segments/1");
        request.Headers.Add("Test-Remote", "1");
        request.Headers.Add("Authorization", $"Bearer {token}");
        request.Headers.Add("X-Uksf-Sha256", hash);
        request.Content = new ByteArrayContent(body);
        var uploaded = await _client.SendAsync(request);
        uploaded.StatusCode.Should().Be(HttpStatusCode.OK);
        (await uploaded.Content.ReadAsStringAsync()).Should()
                                                    .Be($"{{\"run\":\"run\",\"producer\":7,\"segNo\":1,\"sha256\":\"{hash}\",\"status\":\"committed\"}}");
        var manifest = await _client.PutAsync("/telemetry/runs/run/producers/7/manifest", new StringContent("{}"));
        manifest.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var time = await _client.GetAsync("/telemetry/time");
        time.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonDocument.Parse(await time.Content.ReadAsStringAsync()).RootElement.GetProperty("utcMs").GetInt64().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Segment_AcceptsNineMegabyteBody()
    {
        var bytes = TestSegments.SealedOfAtLeast("run", 7, 1, 9 * 1024 * 1024);
        bytes.Length.Should().BeGreaterThan(9 * 1024 * 1024);
        using var request = new HttpRequestMessage(HttpMethod.Put, "/telemetry/runs/run/producers/7/segments/1");
        request.Headers.Add("X-Uksf-Sha256", Convert.ToHexStringLower(SHA256.HashData(bytes)));
        request.Content = new ByteArrayContent(bytes);
        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        new FileInfo(Path.Combine(Root, Convert.ToHexStringLower(SHA256.HashData(bytes)))).Length.Should().Be(bytes.Length);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _temp.Dispose();
    }
}
