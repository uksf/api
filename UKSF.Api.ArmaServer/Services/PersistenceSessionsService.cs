using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.Core;
using static UKSF.Api.ArmaServer.Converters.PersistenceConversionHelpers;

namespace UKSF.Api.ArmaServer.Services;

public interface IPersistenceSessionsService
{
    DomainPersistenceSession Load(string key);

    Task<bool> SaveAsync(
        string key,
        DomainPersistenceSession session,
        string sessionId = "",
        DateTime? enqueuedAt = null,
        string legacyBodySha256 = null,
        int serverPort = 0
    );

    Task<bool> HandleSaveAsync(
        string key,
        string sessionId,
        object sessionData,
        DateTime? enqueuedAt = null,
        string legacyBodySha256 = null,
        int serverPort = 0
    );

    Task<SaveCommitResult> HandleReceiptSaveAsync(
        string key,
        string sessionId,
        object sessionData,
        DateTime enqueuedAt,
        string saveId,
        string sha256,
        int serverPort
    );
}

public class PersistenceSaveRejectedException(string message, Exception innerException = null) : Exception(message, innerException);

public class PersistenceSlotConflictException(string message) : Exception(message);

public class PersistenceSessionsService(IPersistenceSessionsContext context, IUksfLogger logger) : IPersistenceSessionsService
{
    private static readonly TimeSpan ForeignSlotWindow = TimeSpan.FromMinutes(10);

    public DomainPersistenceSession Load(string key)
    {
        return context.GetSingle(x => x.Key == key);
    }

    public async Task<bool> SaveAsync(
        string key,
        DomainPersistenceSession session,
        string sessionId = "",
        DateTime? enqueuedAt = null,
        string legacyBodySha256 = null,
        int serverPort = 0
    )
    {
        session.Key = key;
        session.SavedAt = DateTime.UtcNow;
        session.SaveEnqueuedAt = enqueuedAt;
        session.LegacyBodySha256 = legacyBodySha256;
        session.ServerPort = serverPort;
        RefuseForeignSlot(key, serverPort);

        var applied = await context.SaveIfNewer(session, sessionId);
        if (!applied)
        {
            logger.LogInfo($"persistence_save for key '{key}' enqueued at {enqueuedAt:O} is not newer than the stored save; ignored");
        }

        return applied;
    }

    public async Task<bool> HandleSaveAsync(
        string key,
        string sessionId,
        object sessionData,
        DateTime? enqueuedAt = null,
        string legacyBodySha256 = null,
        int serverPort = 0
    )
    {
        var session = SessionFrom(key, sessionData);
        return await SaveAsync(key, session, sessionId, enqueuedAt, legacyBodySha256, serverPort);
    }

    public Task<SaveCommitResult> HandleReceiptSaveAsync(
        string key,
        string sessionId,
        object sessionData,
        DateTime enqueuedAt,
        string saveId,
        string sha256,
        int serverPort
    )
    {
        var session = SessionFrom(key, sessionData);
        RefuseForeignSlot(key, serverPort);
        session.Key = key;
        session.SavedAt = DateTime.UtcNow;
        session.SaveEnqueuedAt = enqueuedAt;
        return context.CommitReceipt(session, sessionId, saveId, sha256, serverPort);
    }

    private void RefuseForeignSlot(string key, int serverPort)
    {
        if (serverPort == 0)
        {
            return;
        }

        var stored = Load(key);
        if (stored is null || stored.ServerPort == 0 || stored.ServerPort == serverPort)
        {
            return;
        }

        if (stored.SavedAt <= DateTime.UtcNow.Subtract(ForeignSlotWindow))
        {
            return;
        }

        logger.LogWarning($"persistence_save refused for key '{key}': stored port {stored.ServerPort}, request port {serverPort}");
        throw new PersistenceSlotConflictException($"persistence_save for key '{key}' is owned by port {stored.ServerPort}");
    }

    private static DomainPersistenceSession SessionFrom(string key, object sessionData)
    {
        if (sessionData is not Dictionary<string, object> and not List<object>)
        {
            throw new PersistenceSaveRejectedException(
                $"persistence_save data has unexpected type '{sessionData?.GetType().FullName ?? "null"}' for key '{key}'"
            );
        }

        try
        {
            var rawDict = ToDict(sessionData);
            if (rawDict.Count == 0)
            {
                throw new PersistenceSaveRejectedException($"persistence_save data was empty for key '{key}'");
            }

            PersistenceSaveValidator.Validate(key, rawDict);
            return PersistenceConverter.FromHashmap(rawDict);
        }
        catch (Exception exception) when (exception is not PersistenceSaveRejectedException)
        {
            throw new PersistenceSaveRejectedException($"Failed to deserialize persistence session for key '{key}'", exception);
        }
    }
}
