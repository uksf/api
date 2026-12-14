using System.Diagnostics;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class DevRunService
{
    private IReadOnlyList<TrackedProcess> ActiveProcesses(string runId) => _activeProcesses.TryGetValue(runId, out var processes) ? processes : [];

    private async Task LaunchPendingHeadlessClientsAsync(string runId, string recordId)
    {
        if (!_pendingHeadlessClients.TryRemove(runId, out var launch) || !_activeProcesses.ContainsKey(runId))
        {
            return;
        }

        var launched = launch.PendingHeadlessClients
                             .Select(x => OwnedProcesses.Held(
                                         launch.Telemetry.Start(_processUtilities, x.Executable, x.Arguments, ProcessPriorityClass.Normal, x.Slot)
                                     )
                             )
                             .Where(tracked => tracked is not null)
                             .ToList();
        _activeProcesses.AddOrUpdate(runId, launched, (_, existing) => [.. existing, .. launched]);
        await RecordProcessesAsync(recordId, launched);
    }

    private Task RecordProcessesAsync(string recordId, IEnumerable<TrackedProcess> processes) =>
        _context.Update(recordId, Builders<DomainDevRun>.Update.PushEach(x => x.Processes, processes));

    private void KillProcesses(IEnumerable<TrackedProcess> processes)
    {
        foreach (var tracked in processes)
        {
            try
            {
                _processUtilities.KillOwned(tracked);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception);
            }
        }
    }
}
