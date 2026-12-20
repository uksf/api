using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Extensions;

namespace UKSF.Api.Modpack.BuildProcess.Steps.Common;

[BuildStep(Name)]
public class BuildStepRcSmoke : BuildStep
{
    public const string Name = "RC Smoke";
    private const string ArmaRunPathVariable = "BUILD_PATH_ARMA_RUN";
    private const int RunnerDeadlineSeconds = 1020;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(20);

    private IGameServersService _gameServersService;

    protected override Task SetupExecute()
    {
        _gameServersService = ServiceProvider.GetService<IGameServersService>();
        return Task.CompletedTask;
    }

    protected override async Task ProcessExecute()
    {
        var armaRunPath = VariablesService.GetVariable(ArmaRunPathVariable).AsString();
        var scriptPath = Path.Combine(armaRunPath, "app", "bin", "arma-run.js");
        var suitePath = Path.Combine(GetBuildSourcesPath(), "modpack", "tests", "rc-smoke");
        var configPath = Path.Combine(armaRunPath, "config.json");
        var mods = string.Join(',', _gameServersService.GetEnvironmentMods(GameEnvironment.Rc).Select(x => x.Path));
        var arguments = $"\"{scriptPath}\" suite \"{suitePath}\" --config \"{configPath}\" --mode api --deadline {RunnerDeadlineSeconds} --mod \"{mods}\"";

        StepLogger.Log($"Running RC smoke suite: node {arguments}");
        await RunProcess(armaRunPath, "node", arguments, (int)StepTimeout.TotalMilliseconds, log: true, redirectStderrToOutput: true);
    }
}
