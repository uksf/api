using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Services;

public static class InterruptedBuildCleanup
{
    public static async Task<bool> Cancel(IBuildsContext builds, DomainModpackBuild build)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var current = Committed(builds, build.Id);
            if (current is null)
            {
                return false;
            }

            var running = current.Steps.FirstOrDefault(step => step.Running);
            if (running is null)
            {
                return true;
            }

            if (await builds.Update(current, Cancelled(running)))
            {
                continue;
            }
        }

        var committed = Committed(builds, build.Id);
        return committed is not null && committed.Steps.All(step => !step.Running);
    }

    public static async Task<int> CancelRunning(
        IBuildsContext builds,
        IEnumerable<DomainModpackBuild> interrupted,
        Func<DomainModpackBuild, Task<bool>> finish,
        Action<string> unfinished
    )
    {
        var cancelled = 0;
        foreach (var build in interrupted.ToList())
        {
            if (!await Cancel(builds, build) || !await finish(build))
            {
                unfinished(build.Id);
                continue;
            }

            cancelled++;
        }

        return cancelled;
    }

    private static DomainModpackBuild Committed(IBuildsContext builds, string id)
    {
        builds.Refresh();
        return builds.GetSingle(id);
    }

    private static ModpackBuildStep Cancelled(ModpackBuildStep running)
    {
        var step = running.Copy();
        step.Running = false;
        step.Finished = true;
        step.EndTime = DateTime.UtcNow;
        step.BuildResult = ModpackBuildResult.Cancelled;
        if (step.Logs.All(item => item.Text != "Build was interrupted"))
        {
            step.Logs.Add(new ModpackBuildStepLogItem { Text = "Build was interrupted", Colour = "goldenrod" });
        }

        return step;
    }
}
