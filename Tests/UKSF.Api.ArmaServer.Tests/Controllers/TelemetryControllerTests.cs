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

public class TelemetryControllerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-tests", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();
    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private IConfiguration Config(string spool = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["Telemetry:StorageRoot"] = _root, ["Telemetry:SpoolRoot"] = spool })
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
    public async Task MissingOrCorruptObject_RequiresBodyAndIsRewritten()
    {
        var controller = Controller();
        Body(controller, "first");
        await controller.PutSegment("run", 1, 2);
        File.Delete(Path.Combine(_root, Hash("first")));
        Body(controller, "", Hash("first"));
        (await controller.PutSegment("run", 1, 2)).Should().BeOfType<BadRequestResult>();
        File.Exists(Path.Combine(_root, Hash("first"))).Should().BeFalse();
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("duplicate");
        File.WriteAllText(Path.Combine(_root, Hash("first")), "corrupt");
        Body(controller, "first");
        ((TelemetryReceipt)((OkObjectResult)await controller.PutSegment("run", 1, 2)).Value).Status.Should().Be("duplicate");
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

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
