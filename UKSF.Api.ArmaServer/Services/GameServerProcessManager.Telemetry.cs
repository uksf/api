using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    public Task CopyExitedLaunchesAsync(CancellationToken cancellationToken = default) =>
        TelemetryPendingCopy.Run(
            telemetryService,
            tracked => processUtilities.Probe(tracked).State,
            exception => logger.LogError("Telemetry copy failed", exception),
            cancellationToken
        );
}
