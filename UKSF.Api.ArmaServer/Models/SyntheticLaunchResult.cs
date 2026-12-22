using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Models;

public record SyntheticLaunchResult(LaunchedProcess Server, string ProfilePath, string MissionPath, TelemetryLaunch Telemetry = null)
{
    public int ProcessId => Server.ProcessId;
}
