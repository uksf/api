using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Services;

public static class InterruptedBuildCleanup
{
    public static async Task Cancel(IBuildsContext builds, DomainModpackBuild build)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var current = attempt == 0 ? build : builds.GetSingle(build.Id);
            var running = current?.Steps.FirstOrDefault(step => step.Running);
            if (running is null)
            {
                return;
            }

            var step = running.Copy();
            step.Running = false;
            step.Finished = true;
            step.EndTime = DateTime.UtcNow;
            step.BuildResult = ModpackBuildResult.Cancelled;
            if (step.Logs.All(item => item.Text != "Build was interrupted"))
            {
                step.Logs.Add(new ModpackBuildStepLogItem { Text = "Build was interrupted", Colour = "goldenrod" });
            }

            if (await builds.Update(current, step))
            {
                return;
            }
        }
    }
}
