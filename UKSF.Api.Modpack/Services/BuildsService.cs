using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Services;

public interface IBuildsService
{
    IEnumerable<DomainModpackBuild> GetDevBuilds();
    IEnumerable<DomainModpackBuild> GetRcBuilds();
    DomainModpackBuild GetLatestDevBuild();
    DomainModpackBuild GetLatestRcBuild(string version);
    Task UpdateBuild(DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> updateDefinition);
    Task<bool> UpdateBuildStep(DomainModpackBuild build, ModpackBuildStep buildStep);
    Task<DomainModpackBuild> CreateDevBuild(string version, GithubCommit commit, NewBuild newBuild = null);
    Task<DomainModpackBuild> CreateRcBuild(string version, GithubCommit commit);
    Task<DomainModpackBuild> CreateReleaseBuild(string version);
    Task SetBuildRunning(DomainModpackBuild build);
    Task<BuildFinishOutcome> SucceedBuild(DomainModpackBuild build);
    Task<BuildFinishOutcome> FailBuild(DomainModpackBuild build);
    Task<BuildFinishOutcome> CancelBuild(DomainModpackBuild build);
    Task<bool> ReconcileOwnedSteps(DomainModpackBuild build);
    Task<DomainModpackBuild> CreateRebuild(DomainModpackBuild build, string newSha = "");
    Task<int> CancelInterruptedBuilds();
    Task<EmergencyCleanupResult> EmergencyCleanupStuckBuilds(Func<string, bool> cancelLiveRunner);
}

public class BuildsService(
    IBuildsContext buildsContext,
    IBuildStepService buildStepService,
    IAccountContext accountContext,
    IHttpContextService httpContextService,
    IBuildProcessTracker processTracker,
    IUksfLogger logger
) : IBuildsService
{
    public Task UpdateBuild(DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> updateDefinition) =>
        BuildWrite.Update(buildsContext, build, updateDefinition);

    public Task<bool> UpdateBuildStep(DomainModpackBuild build, ModpackBuildStep buildStep)
    {
        return buildsContext.Update(build, buildStep);
    }

    public IEnumerable<DomainModpackBuild> GetDevBuilds()
    {
        return buildsContext.Get(x => x.Environment == GameEnvironment.Development);
    }

    public IEnumerable<DomainModpackBuild> GetRcBuilds()
    {
        return buildsContext.Get(x => x.Environment != GameEnvironment.Development);
    }

    public DomainModpackBuild GetLatestDevBuild()
    {
        return GetDevBuilds().FirstOrDefault();
    }

    public DomainModpackBuild GetLatestRcBuild(string version)
    {
        return GetRcBuilds().FirstOrDefault(x => x.Version == version);
    }

    public async Task<DomainModpackBuild> CreateDevBuild(string version, GithubCommit commit, NewBuild newBuild = null)
    {
        var previousBuild = GetLatestDevBuild();
        var builderId = accountContext.GetSingle(x => x.Email == commit.Author)?.Id;
        DomainModpackBuild build = new()
        {
            Version = version,
            BuildNumber = previousBuild?.BuildNumber + 1 ?? 1,
            Environment = GameEnvironment.Development,
            Commit = commit,
            BuilderId = builderId,
            Steps = buildStepService.GetSteps(GameEnvironment.Development),
            EnvironmentVariables = new Dictionary<string, object> { { "configuration", newBuild?.Configuration ?? "development" } }
        };

        if (previousBuild is not null)
        {
            SetEnvironmentVariables(build, previousBuild, newBuild);
        }

        await buildsContext.Add(build);
        return build;
    }

    public async Task<DomainModpackBuild> CreateRcBuild(string version, GithubCommit commit)
    {
        var previousBuild = GetLatestRcBuild(version);
        var builderId = accountContext.GetSingle(x => x.Email == commit.Author)?.Id;
        DomainModpackBuild build = new()
        {
            Version = version,
            BuildNumber = previousBuild?.BuildNumber + 1 ?? 1,
            Environment = GameEnvironment.Rc,
            Commit = commit,
            BuilderId = builderId,
            Steps = buildStepService.GetSteps(GameEnvironment.Rc),
            EnvironmentVariables = new Dictionary<string, object> { { "configuration", "release" } }
        };

        if (previousBuild is not null)
        {
            SetEnvironmentVariables(build, previousBuild);
        }

        await buildsContext.Add(build);
        return build;
    }

    public async Task<DomainModpackBuild> CreateReleaseBuild(string version)
    {
        var previousBuild = GetRcBuilds().FirstOrDefault(x => x.Version == version);
        if (previousBuild == null)
        {
            throw new InvalidOperationException("Release build requires at least one RC build");
        }

        DomainModpackBuild build = new()
        {
            Version = version,
            BuildNumber = previousBuild.BuildNumber + 1,
            Environment = GameEnvironment.Release,
            Commit = previousBuild.Commit.Clone(),
            BuilderId = httpContextService.GetUserId(),
            Steps = buildStepService.GetSteps(GameEnvironment.Release),
            EnvironmentVariables = new Dictionary<string, object> { { "configuration", "release" } }
        };
        build.Commit.Message = "Release deployment (no content changes)";
        await buildsContext.Add(build);
        return build;
    }

    public async Task<DomainModpackBuild> CreateRebuild(DomainModpackBuild build, string newSha = "")
    {
        var latestBuild = build.Environment == GameEnvironment.Development ? GetLatestDevBuild() : GetLatestRcBuild(build.Version);
        DomainModpackBuild rebuild = new()
        {
            Version = latestBuild.Version,
            BuildNumber = latestBuild.BuildNumber + 1,
            IsRebuild = true,
            Environment = latestBuild.Environment,
            Steps = buildStepService.GetSteps(build.Environment),
            Commit = latestBuild.Commit.Clone(),
            BuilderId = httpContextService.GetUserId(),
            EnvironmentVariables = new Dictionary<string, object>(latestBuild.EnvironmentVariables)
        };
        if (!string.IsNullOrEmpty(newSha))
        {
            rebuild.Commit.After = newSha;
        }

        rebuild.Commit.Message = latestBuild.Environment == GameEnvironment.Release
            ? $"Re-deployment of release {rebuild.Version}"
            : $"Rebuild of #{build.BuildNumber}";
        await buildsContext.Add(rebuild);
        return rebuild;
    }

    public Task SetBuildRunning(DomainModpackBuild build) => BuildWrite.Start(buildsContext, build);

    public Task<BuildFinishOutcome> SucceedBuild(DomainModpackBuild build) =>
        FinishBuild(build, build.Steps.Any(x => x.BuildResult == ModpackBuildResult.Warning) ? ModpackBuildResult.Warning : ModpackBuildResult.Success);

    public Task<BuildFinishOutcome> FailBuild(DomainModpackBuild build) => FinishBuild(build, ModpackBuildResult.Failed);

    public Task<BuildFinishOutcome> CancelBuild(DomainModpackBuild build) => FinishBuild(build, ModpackBuildResult.Cancelled);

    public Task<bool> ReconcileOwnedSteps(DomainModpackBuild build) => BuildWrite.ReconcileOwnedSteps(buildsContext, build);

    public Task<int> CancelInterruptedBuilds() => CancelBuildsWithoutLiveRunner(_ => false);

    private async Task<int> CancelBuildsWithoutLiveRunner(Func<string, bool> cancelLiveRunner)
    {
        var cancelled = await InterruptedBuildCleanup.CancelRunning(
            buildsContext,
            buildsContext.Get(x => x.Running || x.Steps.Any(y => y.Running)).Where(build => !cancelLiveRunner(build.Id)),
            build => BuildWrite.TryFinish(buildsContext, build, ModpackBuildResult.Cancelled),
            id => logger.LogWarning($"Interrupted cleanup left build {id} unfinished because its step update did not commit")
        );
        if (cancelled > 0)
        {
            logger.LogAudit($"Marked {cancelled} interrupted builds as cancelled", "SERVER");
        }

        return cancelled;
    }

    public async Task<EmergencyCleanupResult> EmergencyCleanupStuckBuilds(Func<string, bool> cancelLiveRunner)
    {
        logger.LogWarning("Emergency cleanup of stuck builds initiated");

        try
        {
            var trackedProcesses = processTracker.GetTrackedProcesses().ToList();
            logger.LogInfo($"Found {trackedProcesses.Count} tracked build processes to evaluate for cleanup");

            var signalled = buildsContext.Get(x => x.Running || x.Steps.Any(y => y.Running))
                                         .Select(x => x.Id)
                                         .Concat(trackedProcesses.Select(x => x.BuildId))
                                         .Where(id => id is not null)
                                         .Distinct()
                                         .Where(cancelLiveRunner)
                                         .ToHashSet();
            var killedCount = 0;
            foreach (var orphan in trackedProcesses.Where(x => x.BuildId is not null && !signalled.Contains(x.BuildId)).GroupBy(x => x.BuildId))
            {
                logger.LogWarning($"Killing {orphan.Count()} tracked processes of build {orphan.Key}, which has no live runner");
                killedCount += processTracker.KillTrackedProcesses(orphan.Key);
            }

            var cancelledCount = await CancelBuildsWithoutLiveRunner(id => signalled.Contains(id) || cancelLiveRunner(id));

            var result = new EmergencyCleanupResult { ProcessesKilled = killedCount, BuildsCancelled = cancelledCount };

            logger.LogAudit(
                $"Emergency cleanup completed. Killed {killedCount} tracked build processes and cancelled {cancelledCount} stuck builds.",
                "SERVER"
            );
            return result;
        }
        catch (Exception ex)
        {
            logger.LogError("Emergency cleanup failed", ex);
            throw;
        }
    }

    private async Task<BuildFinishOutcome> FinishBuild(DomainModpackBuild build, ModpackBuildResult result)
    {
        var outcome = await BuildWrite.Finish(buildsContext, build, result);
        if (outcome != BuildFinishOutcome.Finished)
        {
            logger.LogWarning($"Build {build.Id} was not finished as {result}: {outcome}");
        }

        return outcome;
    }

    private static void SetEnvironmentVariables(DomainModpackBuild build, DomainModpackBuild previousBuild, NewBuild newBuild = null)
    {
        SetEnvironmentVariable(build, previousBuild, "ace_updated", "Build ACE", newBuild?.Ace ?? false);
        SetEnvironmentVariable(build, previousBuild, "acre_updated", "Build ACRE", newBuild?.Acre ?? false);
        SetEnvironmentVariable(build, previousBuild, "uksf_air_updated", "Build Air", newBuild?.Air ?? false);
    }

    private static void SetEnvironmentVariable(DomainModpackBuild build, DomainModpackBuild previousBuild, string key, string stepName, bool force)
    {
        if (force)
        {
            build.EnvironmentVariables[key] = true;
            return;
        }

        if (previousBuild.EnvironmentVariables.TryGetValue(key, out var variable))
        {
            var updated = (bool)variable;
            if (updated)
            {
                var step = previousBuild.Steps.FirstOrDefault(x => x.Name == stepName);
                if (step is not null && (!step.Finished || step.BuildResult is ModpackBuildResult.Failed or ModpackBuildResult.Cancelled))
                {
                    build.EnvironmentVariables[key] = true;
                }
            }
        }
    }
}
