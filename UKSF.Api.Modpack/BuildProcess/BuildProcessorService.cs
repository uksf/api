using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.BuildProcess.Steps.Common;
using UKSF.Api.Modpack.BuildProcess.Steps.ReleaseSteps;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;

namespace UKSF.Api.Modpack.BuildProcess;

public interface IBuildProcessorService
{
    Task ProcessBuildWithErrorHandling(DomainModpackBuild build, CancellationTokenSource cancellationTokenSource);
}

public class BuildProcessorService(IServiceProvider serviceProvider, IBuildStepService buildStepService, IBuildsService buildsService, IUksfLogger logger)
    : IBuildProcessorService
{
    public async Task ProcessBuildWithErrorHandling(DomainModpackBuild build, CancellationTokenSource cancellationTokenSource)
    {
        ModpackBuildResult result;
        try
        {
            result = await ProcessBuild(build, cancellationTokenSource);
        }
        catch (Exception exception)
        {
            logger.LogError(exception);
            result = ModpackBuildResult.Failed;
        }

        var outcome = await Finish(build, result);
        if (outcome == BuildFinishOutcome.Blocked && await buildsService.ReconcileOwnedSteps(build))
        {
            outcome = await Finish(build, result);
        }

        if (outcome == BuildFinishOutcome.Blocked)
        {
            throw new InvalidOperationException($"Build {build.Id} could not be finished as {result} because a stored step is still running");
        }
    }

    private Task<BuildFinishOutcome> Finish(DomainModpackBuild build, ModpackBuildResult result) =>
        result switch
        {
            ModpackBuildResult.Cancelled => buildsService.CancelBuild(build),
            ModpackBuildResult.Failed    => buildsService.FailBuild(build),
            _                            => buildsService.SucceedBuild(build)
        };

    private async Task<ModpackBuildResult> ProcessBuild(DomainModpackBuild build, CancellationTokenSource cancellationTokenSource)
    {
        await buildsService.SetBuildRunning(build);

        foreach (var buildStep in build.Steps)
        {
            var stepCommitted = true;
            var step = buildStepService.ResolveBuildStep(buildStep.Name);
            step.Init(
                serviceProvider,
                logger,
                build,
                buildStep,
                updateDefinition => buildsService.UpdateBuild(build, updateDefinition),
                () => CommitStep(build, buildStep, committed => stepCommitted = committed),
                cancellationTokenSource
            );

            if (cancellationTokenSource.IsCancellationRequested)
            {
                await step.Cancel();
                await CommitStep(build, buildStep);
                return ModpackBuildResult.Cancelled;
            }

            try
            {
                await step.Start();
                if (!stepCommitted)
                {
                    return ModpackBuildResult.Failed;
                }

                if (!step.CheckGuards())
                {
                    await step.Skip();
                    if (!stepCommitted)
                    {
                        return ModpackBuildResult.Failed;
                    }

                    continue;
                }

                await step.Setup();
                await step.Process();
                await step.Succeed();
            }
            catch (Exception) when (cancellationTokenSource.IsCancellationRequested)
            {
                await step.Cancel();
                await CommitStep(build, buildStep);
                await ProcessRestore(step, build);
                return ModpackBuildResult.Cancelled;
            }
            catch (Exception exception)
            {
                await step.Fail(exception);
                await ProcessRestore(step, build);
                return ModpackBuildResult.Failed;
            }

            if (!stepCommitted)
            {
                return ModpackBuildResult.Failed;
            }
        }

        return ModpackBuildResult.Success;
    }

    private async Task CommitStep(DomainModpackBuild build, ModpackBuildStep buildStep, Action<bool> committed = null)
    {
        bool stored;
        try
        {
            stored = await buildsService.UpdateBuildStep(build, buildStep);
        }
        catch (Exception exception)
        {
            logger.LogError($"Build step {buildStep.Name} revision {buildStep.Revision} write failed", exception);
            return;
        }

        committed?.Invoke(stored);
        if (!stored)
        {
            logger.LogError($"Build step {buildStep.Name} revision {buildStep.Revision} did not commit");
        }
    }

    private async Task ProcessRestore(IBuildStep runningStep, DomainModpackBuild build)
    {
        if (build.Environment != GameEnvironment.Release || runningStep is BuildStepClean || runningStep is BuildStepBackup)
        {
            return;
        }

        logger.LogInfo($"Attempting to restore repo prior to {build.Version}");
        var restoreSteps = buildStepService.GetStepsForReleaseRestore();
        if (!restoreSteps.Any())
        {
            logger.LogError("Restore steps expected but not found. Won't restore");
            return;
        }

        var lastStepIndex = build.Steps.Last().Index;
        foreach (var restoreStep in restoreSteps)
        {
            restoreStep.Index = ++lastStepIndex;
            await ExecuteRestoreStep(build, restoreStep);
        }
    }

    private async Task ExecuteRestoreStep(DomainModpackBuild build, ModpackBuildStep restoreStep)
    {
        var step = buildStepService.ResolveBuildStep(restoreStep.Name);
        step.Init(
            serviceProvider,
            logger,
            build,
            restoreStep,
            async updateDefinition => await buildsService.UpdateBuild(build, updateDefinition),
            () => CommitStep(build, restoreStep),
            new CancellationTokenSource()
        );
        build.Steps.Add(restoreStep);
        await CommitStep(build, restoreStep);

        try
        {
            await step.Start();
            if (!step.CheckGuards())
            {
                await step.Skip();
            }
            else
            {
                await step.Setup();
                await step.Process();
                await step.Succeed();
            }
        }
        catch (Exception exception)
        {
            await step.Fail(exception);
        }
    }
}
