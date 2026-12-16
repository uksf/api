using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Services;

public class SyntheticServerLauncher : ISyntheticServerLauncher
{
    private readonly IProcessUtilities _processUtilities;
    private readonly Func<string> _profilesRoot;
    private readonly Func<string> _configsRoot;
    private readonly Func<string> _missionsRoot;
    private readonly Func<string> _apiUrl;
    private readonly Action<string> _warn;
    private readonly Func<string, string, Telemetry.TelemetryLaunch> _begin;

    public SyntheticServerLauncher(
        IProcessUtilities processUtilities,
        IVariablesService variablesService,
        IGameServerHelpers gameServerHelpers,
        IUksfLogger logger,
        Telemetry.TelemetryService telemetry
    ) : this(
        processUtilities,
        () => variablesService.GetVariable("SERVER_PATH_PROFILES").AsString(),
        () => variablesService.GetVariable("SERVER_PATH_CONFIGS").AsString(),
        () => variablesService.GetVariable("MISSIONS_PATH").AsString(),
        () => gameServerHelpers.ApiUrl,
        logger.LogWarning,
        telemetry.Begin
    ) { }

    internal SyntheticServerLauncher(
        IProcessUtilities processUtilities,
        string profilesRoot,
        string configsRoot,
        string missionsRoot,
        string apiUrl = "http://localhost:5500",
        Func<string, string, Telemetry.TelemetryLaunch> begin = null
    ) : this(
        processUtilities,
        () => profilesRoot,
        () => configsRoot,
        () => missionsRoot,
        () => apiUrl,
        null,
        begin ?? ((serverId, _) => Telemetry.TelemetryLaunch.Without(serverId))
    ) { }

    private SyntheticServerLauncher(
        IProcessUtilities processUtilities,
        Func<string> profilesRoot,
        Func<string> configsRoot,
        Func<string> missionsRoot,
        Func<string> apiUrl,
        Action<string> warn,
        Func<string, string, Telemetry.TelemetryLaunch> begin
    )
    {
        _processUtilities = processUtilities;
        _profilesRoot = profilesRoot;
        _configsRoot = configsRoot;
        _missionsRoot = missionsRoot;
        _apiUrl = apiUrl;
        _warn = warn;
        _begin = begin;
    }

    public SyntheticLaunchResult Launch(SyntheticLaunchSpec spec)
    {
        var missing = spec.Mods.Where(p => !Directory.Exists(p)).ToList();
        if (missing.Count > 0) throw new InvalidModPathException(missing);

        var profilePath = Path.Combine(_profilesRoot(), spec.ProfileName);
        var configPath = Path.Combine(_configsRoot(), spec.ConfigFileName);
        var missionPath = Path.Combine(_missionsRoot(), spec.MissionName);
        var functionsDir = Path.Combine(missionPath, "functions");

        Directory.CreateDirectory(profilePath);
        Directory.CreateDirectory(missionPath);
        Directory.CreateDirectory(functionsDir);

        File.WriteAllText(configPath, spec.ServerConfig);
        File.WriteAllText(Path.Combine(missionPath, "mission.sqm"), spec.MissionSqm);
        File.WriteAllText(Path.Combine(missionPath, "description.ext"), spec.DescriptionExt);
        foreach (var (name, body) in spec.FunctionFiles)
        {
            File.WriteAllText(Path.Combine(functionsDir, name), body);
        }

        if (spec.MissionFiles is not null)
        {
            foreach (var (name, body) in spec.MissionFiles)
            {
                File.WriteAllText(Path.Combine(missionPath, name), body);
            }
        }

        var serverDirectory = Path.GetDirectoryName(spec.ServerExecutablePath)!;
        var modList = string.Join(";", spec.Mods.Select(x => ArmaModLinks.LaunchPath(serverDirectory, x, OperatingSystem.IsWindows(), _warn)));
        var args = "-server -autoInit" +
                   $" -config=\"{configPath}\"" +
                   $" -profiles=\"{profilePath}\"" +
                   $" -mod=\"{modList}\"" +
                   $" -port={spec.GamePort} -apiport={spec.ApiPort}" +
                   $" -apiUrl=\"{_apiUrl()}\"" +
                   " -bandwidthAlg=2 -hugepages -filePatching -limitFPS=200";

        var serverId = string.IsNullOrWhiteSpace(spec.TelemetryServerId) ? spec.ProfileName : spec.TelemetryServerId;
        var telemetry = _begin(serverId, spec.ServerExecutablePath);
        var server = telemetry.Start(_processUtilities, spec.ServerExecutablePath, args, ProcessPriorityClass.Normal, "dedi", spec.Unit);
        var headlessClients = Enumerable.Range(1, spec.HeadlessClients)
                                        .Select(index => new ProcessLaunch(
                                                    spec.ServerExecutablePath,
                                                    HeadlessClientArguments(spec, profilePath, modList, index),
                                                    $"hc-{index - 1}"
                                                )
                                        )
                                        .ToList();
        return new SyntheticLaunchResult(server, profilePath, missionPath, telemetry, headlessClients);
    }

    private string HeadlessClientArguments(SyntheticLaunchSpec spec, string profilePath, string modList, int index) =>
        $"-client -connect=127.0.0.1:{spec.GamePort} -localhost=127.0.0.1" +
        $" -profiles=\"{profilePath}hc{index}\"" +
        $" -name=hc{index}" +
        $" -mod=\"{modList}\"" +
        $" -apiport={spec.ApiPort + index}" +
        $" -apiUrl=\"{_apiUrl()}\"" +
        " -hugepages -limitFPS=200";
}
