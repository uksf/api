using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Core.ScheduledActions;

public class SelfCreatingScheduledAction : ISelfCreatingScheduledAction
{
    public const string FeatureKey = "SCHEDULED_JOBS";

    private readonly ISchedulerService _schedulerService;
    private readonly IVariablesService _variablesService;

    protected SelfCreatingScheduledAction(ISchedulerService schedulerService, IVariablesService variablesService)
    {
        _schedulerService = schedulerService;
        _variablesService = variablesService;
    }

    public virtual DateTime NextRun => throw new UksfException($"Undefined next run date for action {Name}", 500);
    public virtual TimeSpan RunInterval => throw new UksfException($"Undefined run interval for action {Name}", 500);
    public virtual bool RunOnCreate => false;
    public virtual string Name => "UNNAMED ACTION";

    public virtual DateTime NextRunAfter(DateTime previous)
    {
        return previous + RunInterval;
    }

    public async Task CreateSelf()
    {
        if (!_variablesService.GetFeatureState(FeatureKey))
        {
            await _schedulerService.Cancel(x => x.Action == Name);
            return;
        }

        await _schedulerService.CreateScheduledJob(Name, NextRun, RunInterval);

        if (RunOnCreate)
        {
            _ = Task.Run(() => Run());
        }
    }

    public virtual Task Run(params object[] parameters)
    {
        return Task.FromResult(Task.CompletedTask);
    }

    public virtual Task Reset()
    {
        return Task.CompletedTask;
    }
}
