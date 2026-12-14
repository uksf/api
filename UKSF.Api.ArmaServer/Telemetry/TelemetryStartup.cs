using UKSF.Api.Core;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Telemetry;

internal sealed class TelemetryStartup(TelemetryService service, IVariablesService variables = null, IUksfLogger logger = null) : BackgroundService
{
    private static readonly string[] InstallationKeys = ["SERVER_PATH_RELEASE", "SERVER_PATH_RC", "SERVER_PATH_DEV"];

    internal TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows()) logger?.LogWarning("Telemetry receipts are not power-loss durable on Windows");
        Guard("Telemetry roots are invalid", () => service.AdmitConfiguredRoots(InstallationRoots()));
        Guard("Telemetry temp cleanup failed", service.DeleteAbandonedTemps);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TelemetryPendingCopy.Run(service, stoppingToken);
                await Task.Delay(RetryInterval, service.Clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger?.LogError("Telemetry copy pass failed", exception);
                await Task.Delay(RetryInterval, service.Clock, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    private void Guard(string failure, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            logger?.LogError(failure, exception);
        }
    }

    private IEnumerable<string> InstallationRoots()
    {
        if (variables is null) yield break;
        foreach (var key in InstallationKeys)
        {
            var value = variables.GetVariable(key)?.Item?.ToString();
            if (!string.IsNullOrWhiteSpace(value)) yield return value;
        }
    }
}
