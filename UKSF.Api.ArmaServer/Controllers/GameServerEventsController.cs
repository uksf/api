using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Parsing;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using static UKSF.Api.ArmaServer.Converters.PersistenceConversionHelpers;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("gameservers/events")]
[AllowAnonymous]
[LocalhostOnly]
public class GameServerEventsController(IGameServerEventHandler eventHandler, IServiceScopeFactory scopeFactory, IUksfLogger logger) : ControllerBase
{
    [HttpPost]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> ReceiveEvent()
    {
        var bytes = await ReadBody(Request.Body);
        var body = Encoding.UTF8.GetString(bytes);
        if (body.Length > 0 && body[0] == '\uFEFF')
        {
            body = body[1..];
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return BadRequest("empty body");
        }

        if (!int.TryParse(Request.Headers["X-Api-Port"].ToString(), out var apiPort))
        {
            return BadRequest("missing X-Api-Port header");
        }

        var enqueueAt = Request.Headers["X-Enqueued-At"].ToString();

        Dictionary<string, object> data;
        string type;
        try
        {
            var parsed = SqfNotationParser.ParseAndNormalize(body);
            if (parsed is not List<object> envelope || envelope.Count != 2 || envelope[0] is not string parsedType)
            {
                logger.LogError($"SQF event body is not a [type, data] envelope: {body[..Math.Min(body.Length, 200)]}");
                return Undeliverable("expected [type, data] envelope");
            }

            type = parsedType;
            data = ToDict(envelope[1]);
        }
        catch (FormatException exception)
        {
            logger.LogError($"Failed to parse SQF event body: {body[..Math.Min(body.Length, 200)]}", exception);
            return Undeliverable("malformed SQF body");
        }

        if (!string.IsNullOrEmpty(enqueueAt))
        {
            if (data.ContainsKey("enqueueAt"))
            {
                logger.LogWarning($"SQF payload already contains 'enqueueAt' for type '{type}'; overwriting with header value");
            }

            data["enqueueAt"] = enqueueAt;
        }

        var gameServerEvent = new GameServerEvent
        {
            Type = type,
            ApiPort = apiPort,
            Data = data
        };

        if (type == "persistence_save" && Request.Headers["X-Uksf-Protocol"] == "3")
        {
            return await ReceiveSaveReceipt(bytes, gameServerEvent);
        }

        if (type == "persistence_save")
        {
            gameServerEvent.LegacyBodySha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        if (GameServerEventHandler.IsAcknowledged(type))
        {
            try
            {
                await eventHandler.HandleEventAsync(gameServerEvent);
            }
            catch (PersistenceSlotConflictException)
            {
                return Conflict();
            }
            catch (PersistenceSaveRejectedException exception)
            {
                return Undeliverable(exception.Message);
            }
            catch (Exception exception) when (GameServerEventHandler.IsOrdered(type) && !IsTemporary(exception))
            {
                return Ok();
            }
            catch (Exception)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            return Ok();
        }

        _ = Task.Run(async () =>
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var handler = scope.ServiceProvider.GetRequiredService<IGameServerEventHandler>();
                    await handler.HandleEventAsync(gameServerEvent);
                }
                catch (Exception exception)
                {
                    logger.LogError($"Background handling of game server event '{type}' failed", exception);
                }
            }
        );

        return Accepted();
    }

    private async Task<IActionResult> ReceiveSaveReceipt(byte[] body, GameServerEvent gameServerEvent)
    {
        var saveId = Request.Headers["X-Save-Id"].ToString();
        var claimed = Request.Headers["X-Save-Sha256"].ToString();
        if (!ValidSaveId(saveId) || claimed.Length != 64)
        {
            return Undeliverable("persistence_save receipt requires X-Save-Id and X-Save-Sha256");
        }

        var actual = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        var claimedBytes = Encoding.ASCII.GetBytes(claimed.ToLowerInvariant());
        var actualBytes = Encoding.ASCII.GetBytes(actual);
        if (claimedBytes.Length != actualBytes.Length || !CryptographicOperations.FixedTimeEquals(claimedBytes, actualBytes))
        {
            return Undeliverable("persistence_save body hash does not match X-Save-Sha256");
        }

        try
        {
            var result = await eventHandler.HandleSaveReceiptAsync(gameServerEvent, saveId, actual);
            if (result.Status is SaveCommitStatus.Committed or SaveCommitStatus.Duplicate or SaveCommitStatus.Superseded)
            {
                return Ok(new SaveReceipt(result.Status, result.SaveId, result.Sha256));
            }

            return Undeliverable("persistence_save conflicts with the stored save");
        }
        catch (PersistenceSlotConflictException)
        {
            return Conflict();
        }
        catch (PersistenceSaveRejectedException exception)
        {
            return Undeliverable(exception.Message);
        }
        catch (Exception exception)
        {
            logger.LogError("persistence_save receipt could not be committed", exception);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool IsTemporary(Exception exception) =>
        exception is TimeoutException or MongoConnectionException or MongoNotPrimaryException or MongoNodeIsRecoveringException
            or MongoExecutionTimeoutException;

    private static async Task<byte[]> ReadBody(Stream body)
    {
        using var buffer = new MemoryStream();
        await body.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static bool ValidSaveId(string saveId) => saveId.Length is > 0 and <= 128 && saveId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private IActionResult Undeliverable(string reason)
    {
        var protocol = Request.Headers["X-Uksf-Protocol"].ToString();
        return protocol is "2" or "3" ? UnprocessableEntity(reason) : Ok();
    }
}
