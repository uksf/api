using UKSF.Api.Core;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Telemetry;

internal sealed class TelemetryStartup : IHostedService
{
    private static readonly string[] InstallationKeys = ["SERVER_PATH_RELEASE", "SERVER_PATH_RC", "SERVER_PATH_DEV"];
    private readonly IUksfLogger _logger;
    private readonly TelemetryService _service;
    private readonly IVariablesService _variables;

    public TelemetryStartup(TelemetryService service, IVariablesService variables = null, IUksfLogger logger = null)
    {
        _service = service;
        _variables = variables;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows()) _logger?.LogWarning("Telemetry receipts are not power-loss durable on Windows");
        _service.ValidateInstallations(InstallationRoots());
        _service.DeleteAbandonedTemps();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private IEnumerable<string> InstallationRoots()
    {
        if (_variables is null) yield break;
        foreach (var key in InstallationKeys)
        {
            var value = _variables.GetVariable(key)?.Item?.ToString();
            if (!string.IsNullOrWhiteSpace(value)) yield return value;
        }
    }
}
