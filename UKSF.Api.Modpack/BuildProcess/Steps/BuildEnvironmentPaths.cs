using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

internal static class BuildEnvironmentPaths
{
    public static string GetEnvironmentPath(IVariablesService variablesService, GameEnvironment environment)
    {
        return environment switch
        {
            GameEnvironment.Release     => variablesService.GetVariable("MODPACK_PATH_RELEASE").AsString(),
            GameEnvironment.Rc          => variablesService.GetVariable("MODPACK_PATH_RC").AsString(),
            GameEnvironment.Development => variablesService.GetVariable("MODPACK_PATH_DEV").AsString(),
            _                           => throw new ArgumentException("Invalid build environment")
        };
    }

    public static string GetServerEnvironmentPath(IVariablesService variablesService, GameEnvironment environment)
    {
        return environment switch
        {
            GameEnvironment.Release     => variablesService.GetVariable("SERVER_PATH_RELEASE").AsString(),
            GameEnvironment.Rc          => variablesService.GetVariable("SERVER_PATH_RC").AsString(),
            GameEnvironment.Development => variablesService.GetVariable("SERVER_PATH_DEV").AsString(),
            _                           => throw new ArgumentException("Invalid build environment")
        };
    }

    public static string GetEnvironmentRepoName(GameEnvironment environment)
    {
        return environment switch
        {
            GameEnvironment.Release     => "UKSF",
            GameEnvironment.Rc          => "UKSF-Rc",
            GameEnvironment.Development => "UKSF-Dev",
            _                           => throw new ArgumentException("Invalid build environment")
        };
    }

    public static string GetBuildSourcesPath(IVariablesService variablesService)
    {
        return variablesService.GetVariable("BUILD_PATH_SOURCES").AsString();
    }
}
