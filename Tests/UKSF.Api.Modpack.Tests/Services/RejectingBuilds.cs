using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MongoDB.Driver;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;

namespace UKSF.Api.Modpack.Tests.Services;

public sealed class RejectingBuilds(IBuildsService inner) : IBuildsService
{
    public IEnumerable<DomainModpackBuild> GetDevBuilds() => inner.GetDevBuilds();
    public IEnumerable<DomainModpackBuild> GetRcBuilds() => inner.GetRcBuilds();
    public DomainModpackBuild GetLatestDevBuild() => inner.GetLatestDevBuild();
    public DomainModpackBuild GetLatestRcBuild(string version) => inner.GetLatestRcBuild(version);
    public Task UpdateBuild(DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> updateDefinition) => inner.UpdateBuild(build, updateDefinition);

    public Task<bool> UpdateBuildStep(DomainModpackBuild build, ModpackBuildStep buildStep) =>
        buildStep.Finished ? throw new TimeoutException($"terminal write of step {buildStep.Name} timed out") : inner.UpdateBuildStep(build, buildStep);

    public Task<DomainModpackBuild> CreateDevBuild(string version, GithubCommit commit, NewBuild newBuild = null) =>
        inner.CreateDevBuild(version, commit, newBuild);

    public Task<DomainModpackBuild> CreateRcBuild(string version, GithubCommit commit) => inner.CreateRcBuild(version, commit);
    public Task<DomainModpackBuild> CreateReleaseBuild(string version) => inner.CreateReleaseBuild(version);
    public Task SetBuildRunning(DomainModpackBuild build) => inner.SetBuildRunning(build);
    public Task<BuildFinishOutcome> SucceedBuild(DomainModpackBuild build) => inner.SucceedBuild(build);
    public Task<BuildFinishOutcome> FailBuild(DomainModpackBuild build) => inner.FailBuild(build);
    public Task<BuildFinishOutcome> CancelBuild(DomainModpackBuild build) => inner.CancelBuild(build);
    public Task<bool> ReconcileOwnedSteps(DomainModpackBuild build) => inner.ReconcileOwnedSteps(build);
    public Task<DomainModpackBuild> CreateRebuild(DomainModpackBuild build, string newSha = "") => inner.CreateRebuild(build, newSha);
    public Task<int> CancelInterruptedBuilds() => inner.CancelInterruptedBuilds();
    public Task<EmergencyCleanupResult> EmergencyCleanupStuckBuilds(Func<string, bool> cancelLiveRunner) => inner.EmergencyCleanupStuckBuilds(cancelLiveRunner);
}
