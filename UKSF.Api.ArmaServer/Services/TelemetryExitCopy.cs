using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Services;

internal static class TelemetryExitCopy
{
    public static Task Copy(TelemetryService service, string folder, OwnedProcessState state, CancellationToken cancellationToken = default) =>
        state == OwnedProcessState.Gone ? TelemetryCopy.Ingest(service, folder, null, cancellationToken) : Task.CompletedTask;
}
