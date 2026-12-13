using System.Collections.Concurrent;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private readonly ConcurrentDictionary<string, TelemetryLaunchSession> _telemetryLaunches = new();

    public async Task CopyExitedLaunchesAsync()
    {
        foreach (var record in telemetryService.Launches.All())
        {
            foreach (var slot in record.Slots ?? [])
            {
                if (slot.ProcessId is not > 0 || slot.StartedAt is not { } started || string.IsNullOrEmpty(slot.Folder)) continue;
                var state = processUtilities.Probe(new TrackedProcess(slot.ProcessId.Value, started)).State;
                try
                {
                    await TelemetryExitCopy.Copy(telemetryService, slot.Folder, state);
                }
                catch (Exception exception)
                {
                    logger.LogError($"Telemetry copy failed for '{slot.Folder}'", exception);
                }
            }
        }
    }

    private async Task CopyServerFolder(DomainGameServer server)
    {
        var tracked = server.ServerProcess;
        if (tracked is null || processUtilities.Probe(tracked).State != OwnedProcessState.Gone) return;
        await CopyFolder(server.Id, "dedi", tracked.ProcessId);
    }

    private async Task CopyGoneHeadlessClients(DomainGameServer server)
    {
        foreach (var client in server.HeadlessClients)
        {
            if (processUtilities.Probe(client).State != OwnedProcessState.Gone) continue;
            await CopyFolder(server.Id, null, client.ProcessId);
        }
    }

    private async Task CopyFolder(string serverId, string slot, int processId)
    {
        var folder = FolderFor(serverId, slot, processId);
        if (string.IsNullOrEmpty(folder)) return;
        try
        {
            await TelemetryExitCopy.Copy(telemetryService, folder, OwnedProcessState.Gone);
        }
        catch (Exception exception)
        {
            logger.LogError($"Telemetry copy failed for '{folder}'", exception);
        }
    }

    private string FolderFor(string serverId, string slot, int processId)
    {
        if (_telemetryLaunches.TryGetValue(serverId, out var session))
        {
            var live = session.FolderForProcess(processId);
            if (string.IsNullOrEmpty(live) && slot is not null) live = session.Folder(slot);
            if (!string.IsNullOrEmpty(live)) return live;
        }

        return telemetryService.Launches.All()
                               .Where(record => record.ServerId == serverId)
                               .SelectMany(record => record.Slots ?? [])
                               .FirstOrDefault(item => item.ProcessId == processId)
                               ?.Folder;
    }
}
