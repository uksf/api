using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryStatisticsWorker(TelemetryStatisticsPass pass, IUksfLogger logger) : BackgroundService
{
    internal TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var runId in await pass.Run(DateTime.UtcNow, stoppingToken)) logger.LogInfo($"Telemetry statistics built for run {runId}");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError("Telemetry statistics pass failed", exception);
            }

            await Task.Delay(Interval, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }
}
