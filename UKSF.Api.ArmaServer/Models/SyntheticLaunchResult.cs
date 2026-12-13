using System.Collections.Generic;

namespace UKSF.Api.ArmaServer.Models;

public record ProcessLaunch(string Executable, string Arguments, IReadOnlyDictionary<string, string> Environment = null);

public record SyntheticLaunchResult(int ProcessId, string ProfilePath, string MissionPath, IReadOnlyList<ProcessLaunch> PendingHeadlessClients = null);
