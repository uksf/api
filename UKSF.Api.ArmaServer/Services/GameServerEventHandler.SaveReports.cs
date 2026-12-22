using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerEventHandler
{
    private void ReportUnstoredShutdownSave(int apiPort, string outcome)
    {
        if (outcome is not null && outcome != "delivered")
        {
            logger.LogError($"Server on API port {apiPort} shut down without its save stored by the API: {outcome}");
        }
    }

    private void ReportUnsavedMissionEnd(Dictionary<string, object> data)
    {
        if (IsFalse(data.GetValueOrDefault("saved")))
        {
            logger.LogWarning($"Mission session {data.GetValueOrDefault("sessionId")} ended without a persistence save");
        }
    }

    private void ReportPartialSave(Dictionary<string, object> data)
    {
        if (IsTrue(data.GetValueOrDefault("partial")))
        {
            logger.LogWarning($"Persistence save for key {data.GetValueOrDefault("key")} is partial: the server hit its capture cap");
        }
    }

    private async Task RecordMissionEndSaveAsync(int apiPort, Dictionary<string, object> data)
    {
        var saved = data.GetValueOrDefault("saved");
        var outcome = IsTrue(saved) ? "saved" :
            IsFalse(saved)          ? "not saved" : null;
        if (data.GetValueOrDefault("sessionId")?.ToString() is { Length: > 0 } run && HasShutdownSaveReport(apiPort, run))
        {
            return;
        }

        if (await RecordSaveReportAsync(apiPort, "mission_ended", outcome))
        {
            await PushSaveReportAsync(apiPort);
        }
    }

    private bool HasShutdownSaveReport(int apiPort, string run) => gameServersContext.GetSingle(x => x.ApiPort == apiPort)?.LastSaveReport?.Run == run;

    private async Task PushSaveReportAsync(int apiPort)
    {
        var server = gameServersContext.GetSingle(x => x.ApiPort == apiPort);
        if (server is not null)
        {
            await processManager.PushServerUpdateAsync(server);
        }
    }

    private async Task<bool> RecordSaveReportAsync(int apiPort, string eventName, string outcome, string run = null)
    {
        if (outcome is null || SyntheticApiPorts.IsSynthetic(apiPort))
        {
            return false;
        }

        var server = gameServersContext.GetSingle(x => x.ApiPort == apiPort);
        if (server is null)
        {
            return false;
        }

        var report = new SaveReport
        {
            Event = eventName,
            Outcome = outcome == "" ? "none" : outcome,
            ReportedAt = DateTime.UtcNow,
            Run = run
        };
        await gameServersContext.Update(server.Id, Builders<DomainGameServer>.Update.Set(x => x.LastSaveReport, report));
        return true;
    }

    private static bool IsTrue(object value) => value is true || string.Equals(value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(object value) => value is false || string.Equals(value?.ToString(), "false", StringComparison.OrdinalIgnoreCase);
}
