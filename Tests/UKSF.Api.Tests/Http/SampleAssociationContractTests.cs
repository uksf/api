using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class SampleAssociationContractTests : IAsyncLifetime
{
    private readonly Mock<IResourceMonitor> _monitor = new();
    private readonly Mock<IResourceServerState> _servers = new();
    private ApiHost _host;
    private ResourceSample _latest;

    public async Task InitializeAsync()
    {
        var older = new ResourceSample { At = new DateTime(2026, 12, 12, 20, 14, 56, DateTimeKind.Utc) };
        var newer = new ResourceSample { At = older.At.AddSeconds(10) };
        _latest = older;
        _monitor.Setup(x => x.Supported).Returns(true);
        _monitor.Setup(x => x.Storing).Returns(true);
        _monitor.Setup(x => x.Latest()).Returns(() => _latest);
        _monitor.Setup(x => x.Recent()).Returns(() => [_latest]);
        _servers.Setup(x => x.Current())
                .Returns(() =>
                    {
                        _latest = newer;
                        return new ServerReading([new RunningServer("srv-main", "Main", 41, 182, "Iron Wake", null, [])], 4);
                    }
                );
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton(_monitor.Object);
                services.AddSingleton(_servers.Object);
                services.AddSingleton<IResourceStore, ResourceStore>();
                services.AddSingleton<IResourceRunSummaryStore, ResourceRunSummaryStore>();
            }
        );
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_reading_taken_before_the_latest_sample_is_not_associated_with_that_sample()
    {
        var response = await Admin().GetAsync("/resources/live");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        var live = document.RootElement;
        var latestAt = live.GetProperty("latest").GetProperty("at").GetString();
        live.GetProperty("servers")[0].GetProperty("fps").GetInt32().Should().Be(41);
        live.TryGetProperty("serversSampleAt", out var associated).Should().BeTrue("the live snapshot must say which sample the reading belongs to");
        if (associated.ValueKind != JsonValueKind.Null)
        {
            associated.GetString().Should().NotBe(latestAt, $"reading must not be plotted at sample {latestAt} captured after the FPS read");
        }
    }

    private HttpClient Admin() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Admin);
}
