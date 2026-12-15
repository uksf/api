using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class ResourceSummaryContractTests : IAsyncLifetime
{
    private const string Path = "/resources/runs/summary";
    private static readonly DateTime Start = new(DateTime.UtcNow.AddHours(-6).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    private readonly Mock<IResourceMonitor> _monitor = new();
    private ApiHost _host;
    private ResourceStore _store;

    public async Task InitializeAsync()
    {
        _monitor.Setup(x => x.Storing).Returns(true);
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton(_monitor.Object);
                services.AddSingleton<IResourceStore, ResourceStore>();
                services.AddSingleton<IResourceRunSummaryStore, ResourceRunSummaryStore>();
            }
        );
        _store = new ResourceStore(_host.Database);
        await _store.EnsureCollectionsAsync(CancellationToken.None);
        for (var i = 0; i < 3; i++)
        {
            await _store.SaveRunAsync(Run(Start.AddHours(i), Start.AddHours(i).AddMinutes(30)), CancellationToken.None);
        }

        await _store.InsertSampleAsync(false, Sample(Start.AddMinutes(10)), CancellationToken.None);
        await new ResourceRunSummaryStore(_host.Database, _store, new Clock()).SummariseSettledRunsAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Anonymous_is_unauthorised_and_non_admin_is_forbidden()
    {
        (await _host.Anonymous().GetAsync(Path)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command).GetAsync(Path)).StatusCode.Should()
            .Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Admin_gets_newest_first_summaries_with_exact_camel_case_fields()
    {
        var response = await Admin().GetAsync(Path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var summaries = (await TrainingsHost.Json(response)).EnumerateArray().ToList();
        summaries.Should().HaveCount(3);
        summaries.Select(x => TrainingsHost.PropertyNames(x).ToList())
                 .Should()
                 .AllBeEquivalentTo(
                     new[]
                     {
                         "runId",
                         "runEnd",
                         "samples",
                         "peakPlayers",
                         "avgHostCpuPercent",
                         "avgHostMemoryMiB",
                         "avgArmaCpuCentiCores",
                         "avgArmaMemoryMiB",
                         "partial",
                         "pending"
                     }
                 );
        var oldest = summaries[2];
        oldest.GetProperty("runEnd").GetDateTime().ToUniversalTime().Should().Be(Start.AddMinutes(30));
        oldest.GetProperty("samples").GetInt32().Should().Be(1);
        oldest.GetProperty("peakPlayers").GetInt32().Should().Be(7);
        oldest.GetProperty("avgHostCpuPercent").GetInt32().Should().Be(2);
        oldest.GetProperty("partial").GetBoolean().Should().BeFalse();
        oldest.GetProperty("pending").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData("?limit=2", 2)]
    [InlineData("?limit=0", 1)]
    [InlineData("?limit=9999", 3)]
    [InlineData("", 3)]
    public async Task Limit_is_clamped(string query, int expected)
    {
        var response = await Admin().GetAsync(Path + query);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TrainingsHost.Json(response)).GetArrayLength().Should().Be(expected);
    }

    [Fact]
    public async Task Returns_an_empty_list_when_the_monitor_is_not_storing()
    {
        _monitor.Setup(x => x.Storing).Returns(false);

        var response = await Admin().GetAsync(Path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("[]");
    }

    [Fact]
    public async Task Legacy_runs_list_keeps_its_shape()
    {
        var response = await Admin().GetAsync("/resources/runs");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var run = (await TrainingsHost.Json(response)).EnumerateArray().Last();
        TrainingsHost.PropertyNames(run)
                     .Should()
                     .BeEquivalentTo("id", "kind", "runKey", "label", "start", "end", "instances", "lastArma", "lastSeen", "expireAt");
        run.GetProperty("kind").GetString().Should().Be(RunKinds.Op);
        run.GetProperty("instances").EnumerateArray().Select(x => x.GetString()).Should().Equal("Main");
    }

    private HttpClient Admin() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Admin);

    private static ResourceRun Run(DateTime start, DateTime end) =>
        new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Kind = RunKinds.Op,
            RunKey = ArmaClassifier.OpRunKey,
            Label = "Op",
            Start = start,
            End = end,
            Instances = ["Main"],
            LastArma = end,
            LastSeen = end,
            ExpireAt = end.AddDays(14)
        };

    private static ResourceSample Sample(DateTime at) =>
        new()
        {
            At = at,
            Interval = 30,
            Host = new HostSample
            {
                Cpus = 32,
                Cpu = 63,
                MemTotalMiB = 10000,
                MemAvailableMiB = 6000
            },
            Arma =
            [
                new ArmaSample
                {
                    Series = "gs:main",
                    Label = "Main",
                    Run = ArmaClassifier.OpRunKey,
                    Managed = true,
                    Role = ArmaRoles.Server,
                    Players = 7,
                    Cpu = 100,
                    RssMiB = 1000
                }
            ]
        };
}
