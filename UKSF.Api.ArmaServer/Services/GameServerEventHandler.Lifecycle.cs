using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerEventHandler
{
    private async Task HandleLifecycleReportAsync(GameServerEvent gameServerEvent)
    {
        var (type, apiPort, data) = (gameServerEvent.Type, gameServerEvent.ApiPort, gameServerEvent.Data);
        var enqueuedAt = EnqueueTime(data);
        var report = await lifecycleReports.RecordAsync(apiPort, type, data, enqueuedAt ?? DateTime.UtcNow);
        if (report is null || !ShutdownAccepted(report))
        {
            return;
        }

        var save = report.Participants.FirstOrDefault(x => x is { Name: "persistence", Phase: "shutdown" });
        if (IsTerminal(save) && !HasShutdownSaveReport(apiPort, report.Run))
        {
            ReportUnstoredShutdownSave(apiPort, save.Detail);
            if (await RecordSaveReportAsync(apiPort, "lifecycle_participant", save.Detail, report.Run))
            {
                await PushSaveReportAsync(apiPort);
            }
        }

        await processManager.AdvanceStopPhaseAsync(apiPort, ReportedStopPhase(report, save), type, enqueuedAt);
    }

    private static bool ShutdownAccepted(ServerLifecycleReport report) => report.Goal == "shutdown" || report.Phases.Any(x => x.Goal == "shutdown");

    private static bool IsTerminal(ServerLifecycleParticipant participant) => participant?.Result is "done" or "failed";

    private static StopPhase ReportedStopPhase(ServerLifecycleReport report, ServerLifecycleParticipant save) =>
        report.Phases.Any(x => x.Phase == "close")                             ? StopPhase.Stopping :
        IsTerminal(save) || save is { Result: "working", Detail: "submitted" } ? StopPhase.Delivering :
        report.Phases.Any(x => x.Phase == "shutdown")                          ? StopPhase.Saving : StopPhase.Ending;
}
