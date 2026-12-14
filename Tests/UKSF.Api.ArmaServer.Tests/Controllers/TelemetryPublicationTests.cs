using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryPublicationTests : IDisposable
{
    private static readonly byte[] Segment = TestSegments.Sealed("run", 1, 2, "row");
    private static readonly string SegmentHash = TestSegments.Hash(Segment);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "telemetry-publication-tests", Guid.NewGuid().ToString("N"));
    private readonly ScriptedIndex _index = new();

    private string Root => Path.Combine(_home, "archive");
    private string Installed => Path.Combine(Root, SegmentHash);

    private static TelemetryEntry Entry(string hash) =>
        new()
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 2,
            Sha256 = hash
        };

    private void Preinstall()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(Installed, Segment);
    }

    private async Task<IActionResult> Put()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                                                          new Dictionary<string, string>
                                                              {
                                                                  ["Telemetry:StorageRoot"] = Root, ["Telemetry:StateRoot"] = Path.Combine(_home, "state")
                                                              }
                                                      )
                                                      .Build();
        var controller = new TelemetryController(new TelemetryService(_index, configuration).Started())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        controller.Request.Body = new MemoryStream(Segment);
        controller.Request.Headers["X-Uksf-Sha256"] = SegmentHash;
        return await controller.PutSegment("run", 1, 2);
    }

    private static string Receipt(IActionResult result) => ((TelemetryReceipt)((OkObjectResult)result).Value).Status;

    private static int? Code(IActionResult result) => (result as StatusCodeResult)?.StatusCode ?? (result as ObjectResult)?.StatusCode;

    [Fact]
    public async Task MatchingUnindexedObject_IsAdoptedAndCommitted()
    {
        Preinstall();

        Receipt(await Put()).Should().Be("committed");

        Directory.GetFiles(Root).Should().Equal(Installed);
    }

    [Fact]
    public async Task PrimaryLocalRowAfterAMajorityMiss_PublishesNothing()
    {
        _index.Local = Entry(SegmentHash);

        Code(await Put()).Should().Be(503);

        File.Exists(Installed).Should().BeFalse();
        _index.Inserts.Should().Be(0);
    }

    [Fact]
    public async Task LateSameHashRow_IsDuplicateForAnExistingObjectAndRetryForAFreshlyInstalledOne()
    {
        _index.Found = Entry(SegmentHash);

        Code(await Put()).Should().Be(503);
        File.Exists(Installed).Should().BeTrue();
        Receipt(await Put()).Should().Be("duplicate");
    }

    [Fact]
    public async Task LateDifferentHashRow_RemovesOnlyAFreshlyInstalledObject()
    {
        _index.Found = Entry(new string('a', 64));

        Code(await Put()).Should().Be(409);
        File.Exists(Installed).Should().BeFalse();

        Preinstall();
        Code(await Put()).Should().Be(409);
        File.ReadAllBytes(Installed).Should().Equal(Segment);
    }

    [Fact]
    public async Task PublicationSyncFailure_InsertsNoRow()
    {
        var original = TelemetryDiskSync.Sync;
        TelemetryDiskSync.Sync = root =>
        {
            if (root == Root) throw new IOException("sync failed");
            original(root);
        };
        IActionResult result;
        try
        {
            result = await Put();
        }
        finally
        {
            TelemetryDiskSync.Sync = original;
        }

        Code(result).Should().Be(503);
        _index.Inserts.Should().Be(0);
    }

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, true);
    }

    private sealed class ScriptedIndex : ITelemetryIndex
    {
        public TelemetryEntry Local { get; set; }
        public TelemetryEntry Found { get; set; }
        public int Inserts { get; private set; }

        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
            Task.FromResult<TelemetryEntry>(null);

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) => Task.FromResult(Local);

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default)
        {
            Inserts++;
            return Task.FromResult(Found is null ? new TelemetryInsertResult("inserted", entry) : new TelemetryInsertResult("found", Found));
        }

        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;

        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
