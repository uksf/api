using MongoDB.Driver;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Services;

internal static class BuildWrite
{
    public static async Task Update(IBuildsContext builds, DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> update)
    {
        if (!await builds.TryUpdateOpen(build.Id, update))
        {
            throw new BuildOwnershipLost(build.Id);
        }
    }

    public static async Task Start(IBuildsContext builds, DomainModpackBuild build)
    {
        var start = DateTime.UtcNow;
        if (!await builds.TryUpdateOpen(build.Id, Builders<DomainModpackBuild>.Update.Set(x => x.Running, true).Set(x => x.StartTime, start)))
        {
            throw new BuildOwnershipLost(build.Id);
        }

        build.Running = true;
        build.StartTime = start;
    }

    public static async Task Finish(IBuildsContext builds, DomainModpackBuild build, ModpackBuildResult result)
    {
        if (!await TryFinish(builds, build, result))
        {
            throw new BuildOwnershipLost(build.Id);
        }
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
}
