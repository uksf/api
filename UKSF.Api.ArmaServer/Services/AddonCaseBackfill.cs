using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Services;

public class AddonCaseBackfill(IVariablesService variablesService, IGameServerHelpers gameServerHelpers, IUksfLogger logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = Task.Run(Run, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Run()
    {
        foreach (var root in Roots().Where(Directory.Exists))
        {
            try
            {
                var renamed = AddonFileCase.LowercaseAddons(root);
                if (renamed.Count > 0)
                {
                    logger.LogWarning(
                        $"Lowercased {renamed.Count} add-on names under '{root}'. Fix the mods so they ship lowercase names: {string.Join(", ", renamed.Take(10))}"
                    );
                }
            }
            catch (Exception exception)
            {
                logger.LogError($"Failed to lowercase add-on names under '{root}'", exception);
            }
        }
    }

    private IEnumerable<string> Roots()
    {
        GameEnvironment[] environments = [GameEnvironment.Release, GameEnvironment.Rc, GameEnvironment.Development];
        return environments.Select(gameServerHelpers.GetGameServerModsPaths)
                           .Concat(
                               new[] { "SERVER_PATH_RELEASE", "SERVER_PATH_RC", "SERVER_PATH_DEV" }.Select(key => variablesService.GetVariable(key).AsString())
                           )
                           .Concat(gameServerHelpers.GetGameServerExtraModsPaths())
                           .Where(path => !string.IsNullOrWhiteSpace(path))
                           .Distinct();
    }
}
