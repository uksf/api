using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryBuildGateTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-gate-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryBuildGateTests()
    {
        Directory.CreateDirectory(_archive);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"gate-{ObjectId.GenerateNewId()}");
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
    }

    [Fact]
    public async Task The_endpoint_holds_the_only_build_so_the_worker_does_not_enter()
    {
        await Store("run-a");
        await Store("run-b");
        var calls = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstBuild = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pass = new TelemetryStatisticsPass(
            new TelemetryStatisticsStore(_database),
            () =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstBuild.TrySetResult();
                    release.Task.GetAwaiter().GetResult();
                }

                return _archive;
            },
            Moq.Mock.Of<IUksfLogger>()
        );
        var endpoint = Task.Run(() => new TelemetryStatisticsController(pass).Compute(["run-a"]));

        await firstBuild.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var worker = pass.Run(Received.AddMinutes(3), CancellationToken.None);
        await UntilBlocked(pass);

        try
        {
            calls.Should().Be(2, "the worker's archive check may run, but its build must wait");
        }
        finally
        {
            release.TrySetResult();
        }

        (await endpoint.WaitAsync(TimeSpan.FromSeconds(15))).Should().NotBeNull();
        (await worker.WaitAsync(TimeSpan.FromSeconds(15))).Should().BeEquivalentTo("run-a", "run-b");
    }

    [Fact]
    public async Task The_worker_holds_the_only_build_so_the_endpoint_does_not_enter()
    {
        await Store("run-a");
        await Store("run-b");
        var calls = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstBuild = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pass = new TelemetryStatisticsPass(
            new TelemetryStatisticsStore(_database),
            () =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 1) return _archive;
                if (call == 2)
                {
                    firstBuild.TrySetResult();
                    release.Task.GetAwaiter().GetResult();
                }

                return _archive;
            },
            Moq.Mock.Of<IUksfLogger>()
        );
        var worker = Task.Run(() => pass.Run(Received.AddMinutes(3), CancellationToken.None));

        await firstBuild.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var endpoint = new TelemetryStatisticsController(pass).Compute(["run-a"]);
        await UntilBlocked(pass);

        try
        {
            calls.Should().Be(2, "the endpoint must not open the archive while the worker is building");
        }
        finally
        {
            release.TrySetResult();
        }

        (await worker.WaitAsync(TimeSpan.FromSeconds(15))).Should().BeEquivalentTo("run-a", "run-b");
        (await endpoint.WaitAsync(TimeSpan.FromSeconds(15))).Should().NotBeNull();
    }

    private static async Task UntilBlocked(TelemetryStatisticsPass pass)
    {
        var waiting = typeof(TelemetryStatisticsPass).GetProperty("GateWaiting", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        waiting.Should().NotBeNull("the second caller must be observable while blocked at the build gate");
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < until)
        {
            if ((int)waiting!.GetValue(pass)! > 0) return;
            await Task.Delay(20);
        }

        throw new TimeoutException($"the second caller was not blocked at the build gate, waiting={(int)waiting.GetValue(pass)!}");
    }

    private async Task Store(string run)
    {
        var bytes = new SegmentWriter(run).At(1).Pose("2:1", 0, 0, 0).At(2).Row(20).Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = run,
                ProducerId = 1,
                SegNo = 1,
                Sha256 = hash,
                ReceivedAt = Received
            }
        );
    }
}
