using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class GameServerEventsControllerReceiptTests
{
    private const string Body = """["persistence_save",[["key","k"],["enqueueAt","2026-10-09T18:14:21.108Z"]]]""";
    private readonly Mock<IGameServerEventHandler> _handler = new();
    private readonly GameServerEventsController _sut;

    public GameServerEventsControllerReceiptTests()
    {
        _sut = new GameServerEventsController(_handler.Object, Mock.Of<IServiceScopeFactory>(), Mock.Of<IUksfLogger>());
    }

    [Fact]
    public async Task MatchingReceipt_IsReturnedOnlyAfterTheHandlerCommits()
    {
        var hash = Hash(Body);
        SetRequest(hash, "save-a");
        _handler.Setup(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), "save-a", hash))
                .ReturnsAsync(SaveCommitResult.Of(SaveCommitStatus.Committed, "save-a", hash));

        var result = await _sut.ReceiveEvent();

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        JsonSerializer.Serialize(ok.Value).Should().Be($$"""{"status":"committed","saveId":"save-a","sha256":"{{hash}}"}""");
        _handler.Verify(x => x.HandleEventAsync(It.IsAny<GameServerEvent>()), Times.Never);
    }

    [Fact]
    public async Task Conflict_Returns422WithNoReceipt()
    {
        var hash = Hash(Body);
        SetRequest(hash, "save-a");
        _handler.Setup(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), "save-a", hash))
                .ReturnsAsync(SaveCommitResult.Of(SaveCommitStatus.Conflict, "save-a", hash));

        var result = await _sut.ReceiveEvent();

        result.Should().BeOfType<UnprocessableEntityObjectResult>().Which.StatusCode.Should().Be(422);
        _handler.Verify(x => x.HandleEventAsync(It.IsAny<GameServerEvent>()), Times.Never);
    }

    [Fact]
    public async Task HashMismatch_Is422AndDoesNotWrite()
    {
        SetRequest(new string('a', 64), "save-a");

        var result = await _sut.ReceiveEvent();

        result.Should().BeOfType<UnprocessableEntityObjectResult>();
        _handler.Verify(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task BomBody_ClaimingTheStrippedTextHash_Is422AndDoesNotWrite()
    {
        var text = Encoding.UTF8.GetBytes(Body);
        var raw = new byte[text.Length + 3];
        raw[0] = 0xEF;
        raw[1] = 0xBB;
        raw[2] = 0xBF;
        text.CopyTo(raw, 3);
        SetRawRequest(raw, Hash(Body), "save-a");

        var result = await _sut.ReceiveEvent();

        result.Should().BeOfType<UnprocessableEntityObjectResult>();
        _handler.Verify(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task BomBody_ClaimingTheReceivedByteHash_ReachesTheHandler()
    {
        var text = Encoding.UTF8.GetBytes(Body);
        var raw = new byte[text.Length + 3];
        raw[0] = 0xEF;
        raw[1] = 0xBB;
        raw[2] = 0xBF;
        text.CopyTo(raw, 3);
        var rawHash = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        SetRawRequest(raw, rawHash, "save-a");
        _handler.Setup(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), "save-a", rawHash))
                .ReturnsAsync(SaveCommitResult.Of(SaveCommitStatus.Committed, "save-a", rawHash));

        var result = await _sut.ReceiveEvent();

        result.Should().BeOfType<OkObjectResult>();
        _handler.Verify(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), "save-a", rawHash), Times.Once);
    }

    [Fact]
    public async Task Protocol2Save_StaysABare200()
    {
        SetRequest(Hash(Body), "save-a");
        _sut.ControllerContext.HttpContext.Request.Headers["X-Uksf-Protocol"] = "2";

        var result = await _sut.ReceiveEvent();

        result.Should().BeOfType<OkResult>();
        _handler.Verify(x => x.HandleSaveReceiptAsync(It.IsAny<GameServerEvent>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _handler.Verify(x => x.HandleEventAsync(It.Is<GameServerEvent>(e => e.Type == "persistence_save")), Times.Once);
    }

    private void SetRequest(string hash, string saveId) => SetRawRequest(Encoding.UTF8.GetBytes(Body), hash, saveId);

    private void SetRawRequest(byte[] body, string hash, string saveId)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Body = new MemoryStream(body);
        httpContext.Request.Headers["X-Api-Port"] = "2302";
        httpContext.Request.Headers["X-Uksf-Protocol"] = "3";
        httpContext.Request.Headers["X-Save-Id"] = saveId;
        httpContext.Request.Headers["X-Save-Sha256"] = hash;
        httpContext.Request.Headers["X-Enqueued-At"] = "2026-10-09T18:14:21.108Z";
        _sut.ControllerContext = new ControllerContext { HttpContext = httpContext };
    }

    private static string Hash(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
}
