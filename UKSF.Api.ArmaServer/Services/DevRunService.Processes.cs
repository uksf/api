using System.Diagnostics;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class DevRunService
{
    private async Task LaunchPendingHeadlessClientsAsync(string runId, string recordId)
    {
        if (!_runs.TryGetValue(runId, out var run) || !_pendingHeadlessClients.TryRemove(runId, out var launch))
        {
            return;
        }

        try
        {
            foreach (var headlessClient in launch.PendingHeadlessClients)
            {
                if (!run.TrySpawn(() => launch.Telemetry.Start(
                                      _processUtilities,
                                      headlessClient.Executable,
                                      headlessClient.Arguments,
                                      ProcessPriorityClass.Normal,
                                      headlessClient.Slot
                                  )
                    ))
                {
                    return;
                }
            }
        }
        finally
        {
            await RecordProcessesAsync(recordId, run);
        }
    }

    private Task RecordProcessesAsync(string recordId, SyntheticRun run) =>
        _context.Update(recordId, Builders<DomainDevRun>.Update.Set(x => x.Processes, [.. run.Processes]));
}
