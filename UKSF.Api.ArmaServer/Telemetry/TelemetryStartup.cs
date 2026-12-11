namespace UKSF.Api.ArmaServer.Telemetry;

internal sealed class TelemetryStartup(TelemetryService service) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = service;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
