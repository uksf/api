using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerEventHandler
{
    public async Task<SaveCommitResult> HandleSaveReceiptAsync(GameServerEvent gameServerEvent, string saveId, string sha256)
    {
        var data = gameServerEvent.Data;
        var key = data.GetValueOrDefault("key")?.ToString() ?? string.Empty;
        var sessionId = data.GetValueOrDefault("sessionId")?.ToString() ?? string.Empty;
        var sessionData = data.GetValueOrDefault("data");
        if (string.IsNullOrEmpty(key) || sessionData is null)
        {
            throw new PersistenceSaveRejectedException($"persistence_save event missing key or data (key='{key}', hasData={sessionData is not null})");
        }

        var enqueuedAt = ParseEnqueueAt(data) ?? throw new PersistenceSaveRejectedException($"persistence_save receipt for key '{key}' requires enqueueAt");
        ReportPartialSave(data);
        logger.LogInfo($"persistence_save receipt: key='{key}', saveId='{saveId}', server={gameServerEvent.ApiPort}");
        return await persistenceSessionsService.HandleReceiptSaveAsync(key, sessionId, sessionData, enqueuedAt, saveId, sha256, gameServerEvent.ApiPort);
    }
}
