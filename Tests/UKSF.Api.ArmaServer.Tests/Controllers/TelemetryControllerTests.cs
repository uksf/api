using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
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
    private static readonly byte[] First = TestSegments.Sealed("run", 1, 2, "first");
    private static readonly byte[] Second = TestSegments.Sealed("run", 1, 2, "second");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-tests", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();

    private string FirstPath => Path.Combine(_root, TestSegments.Hash(First));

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

    private TelemetryController Controller(ITelemetryIndex index = null)
    {
        var controller = new TelemetryController(new TelemetryService(index ?? _index, Config()));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        return controller;
    }

    private static void Body(TelemetryController controller, byte[] body, string hash = null)
    {
        controller.Request.Body = new MemoryStream(body);
        controller.Request.Headers["X-Uksf-Sha256"] = hash ?? TestSegments.Hash(body);
    }

    private static string Status(IActionResult result) => ((TelemetryReceipt)((OkObjectResult)result).Value).Status;

    [Fact]
    public async Task DuplicateAndConflict_PreserveOneObjectAndIndex()
    {
        var controller = Controller();
        Body(controller, First);
        Status(await controller.PutSegment("run", 1, 2)).Should().Be("committed");
        Body(controller, First);
        Status(await controller.PutSegment("run", 1, 2)).Should().Be("duplicate");
        Body(controller, Second);
        ((ObjectResult)await controller.PutSegment("run", 1, 2)).StatusCode.Should().Be(409);
        Directory.GetFiles(_root).Should().ContainSingle().Which.Should().Be(FirstPath);
        TestSegments.Unseal(FirstPath).Should().Be(TestSegments.Lines("run", 1, 2, "first"));
        (await _index.Get("run", 1, 2)).Sha256.Should().Be(TestSegments.Hash(First));
    }

    [Fact]
    public async Task HashMatchingBytesThatAreNotASegment_GetNoReceipt()
    {
        var controller = Controller();
        var plain = Encoding.UTF8.GetBytes(TestSegments.Lines("run", 1, 2, "plain"));
        Body(controller, plain);

        (await controller.PutSegment("run", 1, 2)).Should().BeOfType<BadRequestResult>();

        Directory.Exists(_root).Should().BeTrue();
        Directory.GetFiles(_root).Should().BeEmpty();
        (await _index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task SegmentWhoseHeaderNamesAnotherIdentity_GetsNoReceipt()
    {
        var controller = Controller();
        Body(controller, TestSegments.Sealed("run", 1, 3, "elsewhere"));

        (await controller.PutSegment("run", 1, 2)).Should().BeOfType<BadRequestResult>();

        (await _index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task MissingOrCorruptObject_RepairsWithoutReceiptThenNextPutIsDuplicate()
    {
        var controller = Controller();
        Body(controller, First);
        await controller.PutSegment("run", 1, 2);
        File.Delete(FirstPath);
        Body(controller, [], TestSegments.Hash(First));
        (await controller.PutSegment("run", 1, 2)).Should().BeOfType<BadRequestResult>();
        File.Exists(FirstPath).Should().BeFalse();
        Body(controller, First);
        var missing = await controller.PutSegment("run", 1, 2);
        ((StatusCodeResult)missing).StatusCode.Should().Be(503);
        controller.Response.Headers.RetryAfter.ToString().Should().Be("1");
        File.ReadAllBytes(FirstPath).Should().Equal(First);
        Body(controller, First);
        Status(await controller.PutSegment("run", 1, 2)).Should().Be("duplicate");
        File.WriteAllText(FirstPath, "corrupt");
        Body(controller, First);
        ((StatusCodeResult)await controller.PutSegment("run", 1, 2)).StatusCode.Should().Be(503);
        File.ReadAllBytes(FirstPath).Should().Equal(First);
        Body(controller, First);
        Status(await controller.PutSegment("run", 1, 2)).Should().Be("duplicate");
    }

    [Fact]
    public async Task UnconfirmedIndexRow_ReturnsNoReceipt()
    {
        var controller = Controller(new UnconfirmedIndex());
        Body(controller, First);

        var result = await controller.PutSegment("run", 1, 2);

        ((StatusCodeResult)result).StatusCode.Should().Be(503);
        controller.Response.Headers.RetryAfter.ToString().Should().Be("1");
        File.ReadAllBytes(FirstPath).Should().Equal(First);
    }

    [Fact]
    public async Task FailedIndexInsert_Returns503AndARetryCommits()
    {
        var controller = Controller();
        _index.FailInsert = true;
        Body(controller, First);

        ((StatusCodeResult)await controller.PutSegment("run", 1, 2)).StatusCode.Should().Be(503);

        (await _index.Get("run", 1, 2)).Should().BeNull();
        File.ReadAllBytes(FirstPath).Should().Equal(First);
        _index.FailInsert = false;
        Body(controller, First);
        Status(await controller.PutSegment("run", 1, 2)).Should().Be("committed");
        Directory.GetFiles(_root).Should().ContainSingle();
    }

    [Fact]
    public async Task FailedPublication_Returns503WithoutAnIndexRow()
    {
        var controller = Controller();
        Directory.CreateDirectory(FirstPath);
        Body(controller, First);

        ((StatusCodeResult)await controller.PutSegment("run", 1, 2)).StatusCode.Should().Be(503);

        (await _index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public void ArchiveInsideTheConfiguredSpool_IsRefusedAtAdmission()
    {
        var service = new TelemetryService(_index, Config(Path.GetDirectoryName(_root)));

        FluentActions.Invoking(() => service.AdmitConfiguredRoots([])).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ConcurrentSameKey_CommitsOneAndConflicts()
    {
        var first = Controller();
        var second = Controller();
        Body(first, First);
        Body(second, Second);
        var results = await Task.WhenAll(first.PutSegment("run", 1, 2), second.PutSegment("run", 1, 2));
        results.Should().ContainSingle(x => x is OkObjectResult);
        results.Should().ContainSingle(x => x is ObjectResult && ((ObjectResult)x).StatusCode == 409);
        Directory.GetFiles(_root).Should().ContainSingle();
    }

    [Fact]
    public async Task RemoteToken_IsScopedToRunAndProducer()
    {
        var issuer = Controller();
        var issued = (OkObjectResult)await issuer.IssueToken("run", new TelemetryProducerRequest(1));
        var token = ((TelemetryTokenResponse)issued.Value).Token;
        var remote = Controller();
        remote.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.1");
        var body = TestSegments.Sealed("run", 1, 1, "remote");
        Body(remote, body);
        (await remote.PutSegment("run", 1, 1)).Should().BeOfType<UnauthorizedResult>();
        remote.Request.Headers.Authorization = $"Bearer {token}";
        (await remote.PutSegment("other", 1, 1)).Should().BeOfType<UnauthorizedResult>();
        (await remote.PutSegment("run", 2, 1)).Should().BeOfType<UnauthorizedResult>();
        Body(remote, body);
        (await remote.PutSegment("run", 1, 1)).Should().BeOfType<OkObjectResult>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }
}
