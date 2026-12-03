using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.Modpack.Models;

public record ModpackBuildSummary(
    string Id,
    string Version,
    int BuildNumber,
    GameEnvironment Environment,
    ModpackBuildResult BuildResult,
    bool Finished,
    bool Running,
    bool IsRebuild,
    DateTime StartTime,
    DateTime EndTime,
    string BuilderId,
    GithubCommit Commit,
    bool HasSteps,
    bool HasWarning
)
{
    public static ModpackBuildSummary From(DomainModpackBuild build)
    {
        return new ModpackBuildSummary(
            build.Id,
            build.Version,
            build.BuildNumber,
            build.Environment,
            build.BuildResult,
            build.Finished,
            build.Running,
            build.IsRebuild,
            build.StartTime,
            build.EndTime,
            build.BuilderId,
            build.Commit,
            build.Steps.Count > 0,
            build.Steps.Any(step => step.BuildResult == ModpackBuildResult.Warning)
        );
    }
}
