using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerEventHandler
{
    private async Task HandleLegacyShutdownAsync(GameServerEvent gameServerEvent, bool hasNoGameServerRow)
    {
        var (type, apiPort, data) = (gameServerEvent.Type, gameServerEvent.ApiPort, gameServerEvent.Data);
        if (type == "shutdown_stopping")
        {
            var outcome = data.GetValueOrDefault("saveOutcome")?.ToString();
            ReportUnstoredShutdownSave(apiPort, outcome);
            await RecordSaveReportAsync(apiPort, type, outcome);
        }

        if (hasNoGameServerRow)
        {
            return;
        }

        var phase = type switch
        {
            "shutdown_ending"     => StopPhase.Ending,
            "shutdown_saving"     => StopPhase.Saving,
            "shutdown_delivering" => StopPhase.Delivering,
            _                     => StopPhase.Stopping
        };
        await processManager.AdvanceStopPhaseAsync(apiPort, phase, type, EnqueueTime(data));
    }
}
