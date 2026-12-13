using System.Diagnostics;
using System.IO;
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
    private readonly Telemetry.TelemetryLaunchStore _launches;
    private readonly Action<string> _validateSpool;
    private readonly Func<string, string> _resolveSpool;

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
        telemetry.Launches,
        telemetry.ValidateSpool,
        telemetry.ResolveSpool
    ) { }

    internal SyntheticServerLauncher(
        IProcessUtilities processUtilities,
        string profilesRoot,
        string configsRoot,
        string missionsRoot,
        string apiUrl = "http://localhost:5500"
    ) : this(
        processUtilities,
        () => profilesRoot,
        () => configsRoot,
        () => missionsRoot,
        () => apiUrl,
        null,
        new Telemetry.TelemetryLaunchStore(Path.Combine(profilesRoot, "telemetry-state")),
        null,
        executable => Telemetry.TelemetryRoot.Resolve(null, executable)
    ) { }

    private SyntheticServerLauncher(
        IProcessUtilities processUtilities,
        Func<string> profilesRoot,
        Func<string> configsRoot,
        Func<string> missionsRoot,
        Func<string> apiUrl,
        Action<string> warn,
        Telemetry.TelemetryLaunchStore launches,
        Action<string> validateSpool,
        Func<string, string> resolveSpool
    )
    {
        _processUtilities = processUtilities;
        _profilesRoot = profilesRoot;
        _configsRoot = configsRoot;
        _missionsRoot = missionsRoot;
        _apiUrl = apiUrl;
        _warn = warn;
        _launches = launches;
        _validateSpool = validateSpool;
        _resolveSpool = resolveSpool;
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
        var session = Telemetry.TelemetryLaunchSession.Open(
            serverId,
            spec.ServerExecutablePath,
            _launches,
            _validateSpool,
            _resolveSpool(spec.ServerExecutablePath)
        );
        args = session.Decorate(args, "dedi");
        var pid = _processUtilities.LaunchManagedProcess(spec.ServerExecutablePath, args, ProcessPriorityClass.Normal, session.Environment);
        var headlessClients = Enumerable.Range(1, spec.HeadlessClients)
                                        .Select(index => new ProcessLaunch(
                                                    spec.ServerExecutablePath,
                                                    session.Decorate(HeadlessClientArguments(spec, profilePath, modList, index), $"hc-{index - 1}"),
                                                    session.Environment
                                                )
                                        )
                                        .ToList();
        return new SyntheticLaunchResult(pid, profilePath, missionPath, headlessClients);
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
