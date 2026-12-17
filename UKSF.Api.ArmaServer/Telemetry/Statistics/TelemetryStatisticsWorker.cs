using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryStatisticsWorker(IConfiguration configuration, TelemetryStatisticsPass pass, IUksfLogger logger) : BackgroundService
{
    public const string EnabledKey = "Telemetry:Statistics";

    internal TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>(EnabledKey)) return;
        logger.LogInfo("Telemetry statistics are on and legacy statistics processing is off");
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
