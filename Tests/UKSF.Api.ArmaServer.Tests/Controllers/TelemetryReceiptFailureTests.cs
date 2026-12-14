using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryReceiptFailureTests : IDisposable
{
    private static readonly byte[] Segment = TestSegments.Sealed("run", 1, 2, "row");
    private readonly string _home = Path.Combine(Path.GetTempPath(), "telemetry-receipt-tests", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private string _root;

    public TelemetryReceiptFailureTests() => _root = Path.Combine(_home, "archive");

    private string Installed => Path.Combine(_root, TestSegments.Hash(Segment));

    private async Task<IActionResult> Put()
    {
        var service = new TelemetryService(
            _index,
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string>
                                              {
                                                  ["Telemetry:StorageRoot"] = _root, ["Telemetry:StateRoot"] = Path.Combine(_home, "state")
                                              }
                                      )
                                      .Build(),
            logger: _logger.Object
        ).Started();
        var controller = new TelemetryController(service) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        controller.Request.Body = new MemoryStream(Segment);
        controller.Request.Headers["X-Uksf-Sha256"] = TestSegments.Hash(Segment);
        var result = await controller.PutSegment("run", 1, 2);
        if (result is StatusCodeResult { StatusCode: 503 }) controller.Response.Headers.RetryAfter.ToString().Should().Be("1");
        return result;
    }

    private static string Receipt(IActionResult result) => ((TelemetryReceipt)((OkObjectResult)result).Value).Status;

    [Fact]
    public async Task ArchiveThatCannotBeStaged_Returns503WithoutAReceipt()
    {
        Directory.CreateDirectory(_home);
        _root = Path.Combine(_home, "archive-file");
        File.WriteAllText(_root, "not a directory");

        var result = await Put();

        result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
        (await _index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task IndexedWinnerThatCannotBeFlushed_Returns503ThenDuplicateOnceItCan()
    {
        Receipt(await Put()).Should().Be("committed");
        File.SetAttributes(Installed, FileAttributes.ReadOnly);

        var blocked = await Put();
        File.SetAttributes(Installed, FileAttributes.Normal);

        blocked.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
        Receipt(await Put()).Should().Be("duplicate");
    }

    [Fact]
    public async Task UnindexedWinnerThatCannotBeFlushed_Returns503WithoutAnIndexRow()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Installed, Segment);
        File.SetAttributes(Installed, FileAttributes.ReadOnly);

        var blocked = await Put();
        File.SetAttributes(Installed, FileAttributes.Normal);

        blocked.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
        (await _index.Get("run", 1, 2)).Should().BeNull();
        Receipt(await Put()).Should().Be("committed");
    }

    [Fact]
    public async Task TempThatCannotBeDeletedAfterCommit_KeepsTheReceipt()
    {
        Receipt(await Put()).Should().Be("committed");
        var original = TelemetryDiskSync.Sync;
        FileStream held = null;
        TelemetryDiskSync.Sync = root =>
        {
            original(root);
            if (root != _root) return;
            if (OperatingSystem.IsWindows())
            {
                held = new FileStream(Directory.GetFiles(_root, ".*.tmp").Single(), FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            else
            {
                File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
        };
        IActionResult result;
        try
        {
            result = await Put();
        }
        finally
        {
            TelemetryDiskSync.Sync = original;
            held?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Receipt(result).Should().Be("duplicate");
        _logger.Verify(x => x.LogWarning(It.Is<string>(message => message.StartsWith("Telemetry temp"))), Times.Once);
    }

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, true);
    }
}
