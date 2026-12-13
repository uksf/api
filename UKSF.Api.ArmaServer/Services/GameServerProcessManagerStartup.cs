using UKSF.Api.ArmaServer.DataContext;

namespace UKSF.Api.ArmaServer.Services;

public class GameServerProcessManagerStartup(IGameServersContext gameServersContext, IGameServerProcessManager processManager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var tracked = gameServersContext.Get().Any(server => server.ProcessId is not null || server.HeadlessClients.Count > 0);
        if (tracked || processManager.TelemetryCopyPending())
        {
            processManager.EnsureMonitorRunning();
        }

        return processManager.CopyExitedLaunchesAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
