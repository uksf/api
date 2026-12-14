using Microsoft.Extensions.Hosting;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.ScheduledActions;

public class GameDataExportRecoveryStartup(
    IProcessUtilities processUtilities,
    IGameDataExportsContext context,
    IVariablesService variablesService,
    IUksfLogger logger
) : IHostedService
{
    private const int SalvageWindowHours = 24;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SalvageRecentConfigExportsAsync();
            await FailInterruptedRunsAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task FailInterruptedRunsAsync()
    {
        foreach (var record in context.Get(x => x.Status == GameDataExportStatus.Running).ToList())
        {
            foreach (var process in record.Processes)
            {
                try
                {
                    if (processUtilities.KillOwned(process) is not null)
                    {
                        logger.LogInfo($"GameDataExportRecovery: killed orphan PID {process.ProcessId}");
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex);
                }
            }

            record.Status = GameDataExportStatus.FailedLaunch;
            record.CompletedAt = DateTime.UtcNow;
            record.FailureDetail = "API restart while running.";
            await context.Replace(record);
        }
    }

    private async Task SalvageRecentConfigExportsAsync()
    {
        var storageRoot = variablesService.GetVariable("SERVER_PATH_CONFIG_EXPORT").AsString();
        if (!Directory.Exists(storageRoot)) return;

        var cutoff = DateTime.UtcNow.AddHours(-SalvageWindowHours);
        foreach (var file in Directory.EnumerateFiles(storageRoot, "config_*.cpp"))
        {
            var info = new FileInfo(file);
            if (info.LastWriteTimeUtc < cutoff) continue;

            var version = Path.GetFileNameWithoutExtension(file).Replace("config_", "");
            var existing = context.Get(x => x.ModpackVersion == version && x.Status == GameDataExportStatus.Success);
            if (existing.Any()) continue;

            await context.Add(
                new DomainGameDataExport
                {
                    ModpackVersion = version,
                    GameVersion = "unknown",
                    TriggeredAt = info.CreationTimeUtc,
                    CompletedAt = info.LastWriteTimeUtc,
                    Status = GameDataExportStatus.Success,
                    HasConfig = true,
                    FailureDetail = "Salvaged on API restart."
                }
            );
            logger.LogInfo($"GameDataExportRecovery: salvaged {file}");
        }
    }
}
