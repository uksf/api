using System.Diagnostics;

namespace UKSF.Api.ArmaServer.Services;

public partial class DevRunService
{
    private void LaunchPendingHeadlessClients(string runId)
    {
        if (!_runs.TryGetValue(runId, out var run) || !_pendingHeadlessClients.TryRemove(runId, out var launch))
        {
            return;
        }

        foreach (var headlessClient in launch.PendingHeadlessClients)
        {
            if (!run.TrySpawn(unit => launch.Telemetry.Start(
                                  _processUtilities,
                                  headlessClient.Executable,
                                  headlessClient.Arguments,
                                  ProcessPriorityClass.Normal,
                                  headlessClient.Slot,
                                  unit
                              )
                ))
            {
                return;
            }
        }
    }
}
