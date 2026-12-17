using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerEventHandler
{
    private void ReportUnstoredShutdownSave(int apiPort, Dictionary<string, object> data)
    {
        var outcome = data.GetValueOrDefault("saveOutcome")?.ToString();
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

    private Task RecordShutdownSaveAsync(int apiPort, Dictionary<string, object> data) =>
        RecordSaveReportAsync(apiPort, "shutdown_stopping", data.GetValueOrDefault("saveOutcome")?.ToString());

    private Task RecordMissionEndSaveAsync(int apiPort, Dictionary<string, object> data)
    {
        var saved = data.GetValueOrDefault("saved");
        var outcome = IsTrue(saved) ? "saved" :
            IsFalse(saved)          ? "not saved" : null;
        return RecordSaveReportAsync(apiPort, "mission_ended", outcome);
    }

    private async Task RecordSaveReportAsync(int apiPort, string eventName, string outcome)
    {
        if (outcome is null || SyntheticApiPorts.IsSynthetic(apiPort))
        {
            return;
        }

        var server = gameServersContext.GetSingle(x => x.ApiPort == apiPort);
        if (server is null)
        {
            return;
        }

        var report = new SaveReport
        {
            Event = eventName,
            Outcome = outcome == "" ? "none" : outcome,
            ReportedAt = DateTime.UtcNow
        };
        await gameServersContext.Update(server.Id, Builders<DomainGameServer>.Update.Set(x => x.LastSaveReport, report));
    }

    private static bool IsTrue(object value) => value is true || string.Equals(value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(object value) => value is false || string.Equals(value?.ToString(), "false", StringComparison.OrdinalIgnoreCase);
}
