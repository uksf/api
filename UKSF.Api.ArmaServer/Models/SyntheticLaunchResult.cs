using System.Collections.Generic;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Models;

public record ProcessLaunch(string Executable, string Arguments, string Slot);

public record SyntheticLaunchResult(
    LaunchedProcess Server,
    string ProfilePath,
    string MissionPath,
    TelemetryLaunch Telemetry = null,
    IReadOnlyList<ProcessLaunch> PendingHeadlessClients = null
)
{
    public int ProcessId => Server.ProcessId;
}
