using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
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
public class TelemetryControllerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-tests", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();
    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private IConfiguration Config(string spool = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(
                                      new Dictionary<string, string>
                                      {
                                          ["Telemetry:StorageRoot"] = _root,
                                          ["Telemetry:StateRoot"] = _root + "-state",
                                          ["Telemetry:SpoolRoot"] = spool
                                      }
                                  )
                                  .Build();

    private TelemetryController Controller()
    {
        var controller = new TelemetryController(new TelemetryService(_index, Config()));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        return controller;
    }

    private static void Body(TelemetryController controller, string body, string hash = null)
    {
        controller.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        controller.Request.Headers["X-Uksf-Sha256"] = hash ?? Hash(body);
    }

    [Fact]
    public async Task DuplicateAndConflict_PreserveOneObjectAndIndex()
    {
        var controller = Controller();
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("committed");
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("duplicate");
        Body(controller, "different");
        ((ObjectResult)await controller.PutSegment("run", 1, 2)).StatusCode.Should().Be(409);
        Directory.GetFiles(_root).Should().ContainSingle().Which.Should().Be(Path.Combine(_root, Hash("first")));
        File.ReadAllText(Path.Combine(_root, Hash("first"))).Should().Be("first");
        (await _index.Get("run", 1, 2)).Sha256.Should().Be(Hash("first"));
    }

    [Fact]
    public async Task MissingOrCorruptObject_RepairsWithoutReceiptThenNextPutIsDuplicate()
    {
        var controller = Controller();
        Body(controller, "first");
        await controller.PutSegment("run", 1, 2);
        var path = Path.Combine(_root, Hash("first"));
        File.Delete(path);
        Body(controller, "", Hash("first"));
        (await controller.PutSegment("run", 1, 2)).Should().BeOfType<BadRequestResult>();
        File.Exists(path).Should().BeFalse();
        Body(controller, "first");
        var missing = await controller.PutSegment("run", 1, 2);
        ((StatusCodeResult)missing).StatusCode.Should().Be(503);
        controller.Response.Headers.RetryAfter.ToString().Should().Be("1");
        missing.Should().NotBeOfType<OkObjectResult>();
        File.ReadAllText(path).Should().Be("first");
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("duplicate");
        File.WriteAllText(path, "corrupt");
        Body(controller, "first");
        var corrupt = await controller.PutSegment("run", 1, 2);
        ((StatusCodeResult)corrupt).StatusCode.Should().Be(503);
        controller.Response.Headers.RetryAfter.ToString().Should().Be("1");
        File.ReadAllText(path).Should().Be("first");
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("duplicate");
    }

    [Fact]
    public async Task UnconfirmedIndexRow_ReturnsNoReceipt()
    {
        var controller = new TelemetryController(new TelemetryService(new UnconfirmedIndex(), Config()));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        Body(controller, "first");
        var result = await controller.PutSegment("run", 1, 2);
        ((StatusCodeResult)result).StatusCode.Should().Be(503);
        controller.Response.Headers.RetryAfter.ToString().Should().Be("1");
        result.Should().NotBeOfType<OkObjectResult>();
        File.ReadAllText(Path.Combine(_root, Hash("first"))).Should().Be("first");
    }

    [Fact]
    public async Task InterruptedIndexInsert_LeavesReusableObjectAndRetryCommits()
    {
        var controller = Controller();
        _index.FailInsert = true;
        Body(controller, "first");
        await FluentActions.Invoking(() => controller.PutSegment("run", 1, 2)).Should().ThrowAsync<IOException>();
        (await _index.Get("run", 1, 2)).Should().BeNull();
        File.ReadAllText(Path.Combine(_root, Hash("first"))).Should().Be("first");
        _index.FailInsert = false;
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("committed");
        Directory.GetFiles(_root).Should().ContainSingle();
    }

    [Fact]
    public void ArchiveInsideSpool_IsRefused()
    {
        Action create = () => new TelemetryService(_index, Config(Path.GetDirectoryName(_root)));
        create.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ConcurrentSameKey_CommitsOneAndConflicts()
    {
        var first = Controller();
        var second = Controller();
        Body(first, "first");
        Body(second, "second");
        var results = await Task.WhenAll(first.PutSegment("run", 1, 2), second.PutSegment("run", 1, 2));
        results.Should().ContainSingle(x => x is OkObjectResult);
        results.Should().ContainSingle(x => x is ObjectResult && ((ObjectResult)x).StatusCode == 409);
        Directory.GetFiles(_root).Should().ContainSingle();
    }

    [Fact]
    public void Launch_RecordsDistinctFoldersAndArguments()
    {
        var service = new TelemetryService(_index, Config());
        var executable = Path.Combine(_root + "-exe", "arma.exe");
        var launch = TelemetryLaunchSession.Begin("server", executable, service);
        launch.Decorate("-port=1", "dedi").Should().Be($"-port=1 -uksfTelemetryServer=server -uksfTelemetrySlot=dedi -uksfTelemetryLaunch={launch.LaunchId}");
        launch.Decorate("", "hc-0").Should().Contain($"-uksfTelemetrySlot=hc-0 -uksfTelemetryLaunch={launch.LaunchId}");
        launch.Folder("dedi").Should().Be(Path.Combine(_root + "-exe", "uksf_telemetry", "v3", "server", "dedi", launch.LaunchId));
        launch.Folder("hc-0").Should().Be(Path.Combine(_root + "-exe", "uksf_telemetry", "v3", "server", "hc-0", launch.LaunchId));
        launch.Note("dedi", new UKSF.Api.ArmaServer.Models.TrackedProcess(123, DateTime.UnixEpoch, "boot-a", 9));
        var record = service.Launches.All().Should().ContainSingle().Subject;
        record.Slot.Should().Be("dedi");
        record.ProcessId.Should().Be(123);
        record.BootId.Should().Be("boot-a");
        record.StartTicks.Should().Be(9);
        record.Copied.Should().BeFalse();
    }

    [Fact]
    public async Task RemoteToken_IsScopedToRunAndProducer()
    {
        var issuer = Controller();
        var issued = (OkObjectResult)await issuer.IssueToken("run", new TelemetryProducerRequest(1));
        var token = ((TelemetryTokenResponse)issued.Value).Token;
        var remote = Controller();
        remote.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.1");
        Body(remote, "body");
        (await remote.PutSegment("run", 1, 1)).Should().BeOfType<UnauthorizedResult>();
        remote.Request.Headers.Authorization = $"Bearer {token}";
        (await remote.PutSegment("other", 1, 1)).Should().BeOfType<UnauthorizedResult>();
        (await remote.PutSegment("run", 2, 1)).Should().BeOfType<UnauthorizedResult>();
        (await remote.PutSegment("run", 1, 1)).Should().BeOfType<OkObjectResult>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }
}
