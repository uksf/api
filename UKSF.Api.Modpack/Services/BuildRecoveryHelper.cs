using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Services;

internal static class BuildRecoveryHelper
{
    public static async Task<int> CancelInterruptedBuilds(
        IBuildsContext buildsContext,
        Func<DomainModpackBuild, ModpackBuildResult, Task> finishBuild,
        IUksfLogger logger
    )
    {
        var builds = buildsContext.Get(x => x.Running || x.Steps.Any(y => y.Running)).ToList();
        if (builds.Count == 0)
        {
            return 0;
        }

        var tasks = builds.Select(async build =>
            {
                var runningStep = build.Steps.FirstOrDefault(x => x.Running);
                if (runningStep is not null)
                {
                    runningStep.Running = false;
                    runningStep.Finished = true;
                    runningStep.EndTime = DateTime.UtcNow;
                    runningStep.BuildResult = ModpackBuildResult.Cancelled;
                    runningStep.Logs = [..runningStep.Logs, new ModpackBuildStepLogItem { Text = "Build was interrupted", Colour = "goldenrod" }];
                    await buildsContext.Update(build, runningStep);
                }

                await finishBuild(build, ModpackBuildResult.Cancelled);
            }
        );

        await Task.WhenAll(tasks);
        logger.LogAudit($"Marked {builds.Count} interrupted builds as cancelled", "SERVER");
        return builds.Count;
    }

    public static async Task<EmergencyCleanupResult> EmergencyCleanupStuckBuilds(
        IBuildProcessTracker processTracker,
        Func<Task<int>> cancelInterruptedBuilds,
        IUksfLogger logger
    )
    {
        logger.LogWarning("Emergency cleanup of stuck builds initiated");

        try
        {
            var trackedProcesses = processTracker.GetTrackedProcesses().ToList();
            logger.LogInfo($"Found {trackedProcesses.Count} tracked build processes to evaluate for cleanup");

            var cutoffTime = DateTime.UtcNow.AddMinutes(-5);
            foreach (var trackedProcess in trackedProcesses.Where(p => p.StartTime < cutoffTime))
            {
                logger.LogWarning(
                    $"Killing long-running tracked process {trackedProcess.ProcessId} (running for {(DateTime.UtcNow - trackedProcess.StartTime).TotalMinutes:F1} minutes): {trackedProcess.Description}"
                );
            }

            var killedCount = processTracker.KillTrackedProcesses();
            var cancelledCount = await cancelInterruptedBuilds();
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
}
