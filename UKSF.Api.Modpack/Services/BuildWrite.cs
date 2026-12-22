using MongoDB.Driver;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Services;

internal static class BuildWrite
{
    public static async Task Update(IBuildsContext builds, DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> update)
    {
        if (!await builds.TryUpdateOpen(build.Id, update))
        {
            throw Rejected(build.Id);
        }
    }

    public static async Task Start(IBuildsContext builds, DomainModpackBuild build)
    {
        var start = DateTime.UtcNow;
        if (!await builds.TryUpdateOpen(build.Id, Builders<DomainModpackBuild>.Update.Set(x => x.Running, true).Set(x => x.StartTime, start)))
        {
            throw Rejected(build.Id);
        }

        build.Running = true;
        build.StartTime = start;
    }

    public static async Task<bool> TryFinish(IBuildsContext builds, DomainModpackBuild build, ModpackBuildResult result)
    {
        var end = DateTime.UtcNow;
        if (!await builds.TryFinish(build.Id, result, end))
        {
            return false;
        }

        build.Running = false;
        build.Finished = true;
        build.BuildResult = result;
        build.EndTime = end;
        return true;
    }

    public static async Task<BuildFinishOutcome> Finish(IBuildsContext builds, DomainModpackBuild build, ModpackBuildResult result)
    {
        if (await TryFinish(builds, build, result))
        {
            return BuildFinishOutcome.Finished;
        }

        return Committed(builds, build.Id) is { Finished: false } ? BuildFinishOutcome.Blocked : BuildFinishOutcome.Closed;
    }

    public static async Task<bool> ReconcileOwnedSteps(IBuildsContext builds, DomainModpackBuild build)
    {
        var committed = Committed(builds, build.Id);
        if (committed is null || committed.Finished)
        {
            return true;
        }

        foreach (var stored in committed.Steps.Where(step => step.Running))
        {
            var local = build.Steps.FirstOrDefault(step => step.Index == stored.Index);
            if (local is null || local.Running)
            {
                return false;
            }

            var terminal = local.Copy();
            terminal.Revision = stored.Revision;
            if (!await builds.Update(build, terminal))
            {
                return false;
            }

            local.Revision = terminal.Revision;
        }

        return true;
    }

    private static DomainModpackBuild Committed(IBuildsContext builds, string id)
    {
        builds.Refresh();
        return builds.GetSingle(id);
    }

    private static InvalidOperationException Rejected(string id) => new($"Build {id} write was rejected because the build is finished or no longer exists");
}
