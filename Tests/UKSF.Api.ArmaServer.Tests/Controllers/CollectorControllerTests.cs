using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Collector;
using UKSF.Api.ArmaServer.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class CollectorControllerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "collector-tests", Guid.NewGuid().ToString("N"));
    private readonly CollectorMemoryIndex _index = new();

    private CollectorController Controller(IPAddress address = null)
    {
        var config = new ConfigurationBuilder()
                     .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string> { ["Collector:StorageRoot"] = _root })
                     .Build();
        var controller = new CollectorController(new CollectorService(_index, config));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Connection.RemoteIpAddress = address ?? IPAddress.Loopback;
        return controller;
    }

    private static void Body(CollectorController controller, string body, string hash = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        controller.Request.Body = new MemoryStream(bytes);
        controller.Request.Headers["X-Uksf-Sha256"] = hash ?? Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    [Fact]
    public async Task Segment_CommitsThenReturnsDuplicate_AndRejectsDifferentContent()
    {
        var controller = Controller();
        Body(controller, "first");
        var committed = (OkObjectResult)await controller.PutSegment("run", 1, 2);
        ((CollectorReceipt)committed.Value).Receipt.Should().Be("committed");
        File.ReadAllText(Path.Combine(_root, "run", "1", "2.seg")).Should().Be("first");
        Body(controller, "first");
        var duplicate = (OkObjectResult)await controller.PutSegment("run", 1, 2);
        ((CollectorReceipt)duplicate.Value).Receipt.Should().Be("duplicate");
        Body(controller, "different");
        var conflict = (ObjectResult)await controller.PutSegment("run", 1, 2);
        conflict.StatusCode.Should().Be(409);
        File.ReadAllText(Path.Combine(_root, "run", "1", "2.seg")).Should().Be("first");
    }

    [Fact]
    public async Task Segment_WithBadHash_ReturnsBadRequest()
    {
        var controller = Controller();
        Body(controller, "body", new string('0', 64));
        (await controller.PutSegment("run", 1, 2)).Should().BeOfType<BadRequestResult>();
    }

    [Fact]
    public async Task Manifest_ReturnsNullSegmentNumber()
    {
        var controller = Controller();
        Body(controller, "{}");
        var result = (OkObjectResult)await controller.PutManifest("run", 1);
        var receipt = (CollectorReceipt)result.Value;
        receipt.SegNo.Should().BeNull();
        receipt.Receipt.Should().Be("committed");
    }

    [Fact]
    public async Task RemoteUpload_RequiresTokenScopedToRunAndProducer()
    {
        var issuer = Controller();
        var issued = (OkObjectResult)await issuer.IssueToken("run", new CollectorProducerRequest(1));
        var token = ((CollectorTokenResponse)issued.Value).Token;
        _index.LastToken.Hash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
        _index.LastToken.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddDays(31), TimeSpan.FromSeconds(5));
        var issuedAt = _index.LastToken.ExpiresAt.AddDays(-31);
        (await _index.ValidToken(_index.LastToken.Hash, "run", 1, issuedAt.AddDays(30).AddHours(23))).Should().BeTrue();
        (await _index.ValidToken(_index.LastToken.Hash, "run", 1, issuedAt.AddDays(31).AddMinutes(1))).Should().BeFalse();
        var remote = Controller(IPAddress.Parse("198.51.100.1"));
        Body(remote, "body");
        (await remote.PutSegment("run", 1, 1)).Should().BeOfType<UnauthorizedResult>();
        remote.Request.Headers.Authorization = $"Bearer {token}";
        (await remote.PutSegment("other", 1, 1)).Should().BeOfType<UnauthorizedResult>();
        (await remote.PutSegment("run", 2, 1)).Should().BeOfType<UnauthorizedResult>();
        (await remote.PutSegment("run", 1, 1)).Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task ConcurrentSameKey_DifferentBodies_CommitOnlyOne()
    {
        _index.SynchronizeReads = true;
        var first = Controller();
        var second = Controller();
        Body(first, "first");
        Body(second, "second");
        var results = await Task.WhenAll(first.PutSegment("run", 1, 3), second.PutSegment("run", 1, 3));
        results.Should().ContainSingle(x => x is OkObjectResult);
        results.Should().ContainSingle(x => x is ObjectResult && ((ObjectResult)x).StatusCode == 409);
        var receipt = (CollectorReceipt)((OkObjectResult)Array.Find(results, x => x is OkObjectResult)).Value;
        var bytes = await File.ReadAllBytesAsync(Path.Combine(_root, "run", "1", "3.seg"));
        Convert.ToHexStringLower(SHA256.HashData(bytes)).Should().Be(receipt.Sha256);
    }

    [Fact]
    public async Task ConcurrentSameKey_SameBody_ReturnsCommittedAndDuplicate()
    {
        _index.SynchronizeReads = true;
        var first = Controller();
        var second = Controller();
        Body(first, "same");
        Body(second, "same");
        var results = await Task.WhenAll(first.PutSegment("run", 1, 4), second.PutSegment("run", 1, 4));
        var firstReceipt = (CollectorReceipt)((OkObjectResult)results[0]).Value;
        var secondReceipt = (CollectorReceipt)((OkObjectResult)results[1]).Value;
        new[] { firstReceipt.Receipt, secondReceipt.Receipt }.Should().BeEquivalentTo("committed", "duplicate");
        File.ReadAllText(Path.Combine(_root, "run", "1", "4.seg")).Should().Be("same");
    }

    [Fact]
    public async Task ExistingFileWithoutIndex_IsReconciledOnRetry()
    {
        var directory = Path.Combine(_root, "run", "1");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "5.seg"), "recovered");
        var controller = Controller();
        Body(controller, "recovered");
        var response = (OkObjectResult)await controller.PutSegment("run", 1, 5);
        ((CollectorReceipt)response.Value).Receipt.Should().Be("duplicate");
        (await _index.Get("run", 1, 5)).Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("recovered"))));
    }

    [Fact]
    public async Task ForwardedLoopback_RequiresToken()
    {
        var controller = Controller();
        controller.Request.Headers["X-Forwarded-For"] = "198.51.100.1";
        Body(controller, "body");
        (await controller.PutSegment("run", 1, 1)).Should().BeOfType<UnauthorizedResult>();
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    public async Task UnsafeRunId_IsRejected(string runId)
    {
        var controller = Controller();
        Body(controller, "body");
        (await controller.PutSegment(runId, 1, 1)).Should().BeOfType<BadRequestResult>();
    }

    [Fact]
    public async Task SignedIdsAndDottedRunId_AreAccepted()
    {
        var controller = Controller();
        Body(controller, "body");
        var response = (OkObjectResult)await controller.PutSegment("run.name", -1, -2);
        var receipt = (CollectorReceipt)response.Value;
        receipt.ProducerId.Should().Be(-1);
        receipt.SegNo.Should().Be(-2);
        File.ReadAllText(Path.Combine(_root, "run.name", "-1", "-2.seg")).Should().Be("body");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
