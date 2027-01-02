using System.Collections.Concurrent;
using System.Text.Json;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.ScheduledActions;

namespace UKSF.Api.Core.Services;

public interface ISchedulerService
{
    void Load();
    Task CreateAndScheduleJob(string actionName, DateTime next, TimeSpan interval, params object[] actionParameters);
    Task<DomainScheduledJob> CreateScheduledJob(string actionName, DateTime next, TimeSpan interval, params object[] actionParameters);
    Task Cancel(Func<DomainScheduledJob, bool> predicate);
}

public class SchedulerService(ISchedulerContext context, IScheduledActionFactory scheduledActionFactory, IClock clock, IUksfLogger uksfLogger)
    : ISchedulerService
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTasks = new();

    public void Load()
    {
        context.Get().ToList().ForEach(Schedule);
    }

    public async Task CreateAndScheduleJob(string actionName, DateTime next, TimeSpan interval, params object[] actionParameters)
    {
        var job = await CreateScheduledJob(actionName, next, interval, actionParameters);
        Schedule(job);
    }

    public async Task Cancel(Func<DomainScheduledJob, bool> predicate)
    {
        var job = context.GetSingle(predicate);
        if (job == null)
        {
            return;
        }

        CancelAndDisposeToken(job.Id);
        await context.Delete(job);
    }

    public async Task<DomainScheduledJob> CreateScheduledJob(string actionName, DateTime next, TimeSpan interval, params object[] actionParameters)
    {
        var serializedParameters = actionParameters.Length > 0 ? JsonSerializer.Serialize(actionParameters, DefaultJsonSerializerOptions.Options) : null;
        var job = context.GetSingle(x => x.Action == actionName && x.ActionParameters == serializedParameters);
        if (job is not null)
        {
            if (job.Interval != interval)
            {
                await context.Update(job.Id, x => x.Interval, interval);
            }

            return job;
        }

        job = new DomainScheduledJob
        {
            Next = next,
            Action = actionName,
            ActionParameters = serializedParameters
        };

        if (interval != TimeSpan.Zero)
        {
            job.Interval = interval;
            job.Repeat = true;
        }

        await context.Add(job);
        return job;
    }

    private void Schedule(DomainScheduledJob job)
    {
        CancellationTokenSource token = new();
        CancelAndDisposeToken(job.Id);
        _activeTasks[job.Id] = token;

        _ = Task.Run(
            async () =>
            {
                var now = clock.UtcNow();
                if (now < job.Next)
                {
                    var delay = job.Next - now;
                    await Task.Delay(delay, token.Token);
                    if (IsCancelled(job, token))
                    {
                        return;
                    }
                }
                else
                {
                    if (job.Repeat)
                    {
                        var nowLessInterval = now - job.Interval;
                        while (job.Next < nowLessInterval)
                        {
                            job.Next = AdvanceNext(job);
                        }
                    }
                }

                try
                {
                    await ExecuteAction(job);
                }
                catch (Exception exception)
                {
                    uksfLogger.LogError(exception);
                }

                if (job.Repeat)
                {
                    job.Next = AdvanceNext(job);
                    await SetNext(job);
                    Schedule(job);
                }
                else
                {
                    await context.Delete(job);
                    CancelAndDisposeToken(job.Id);
                }
            },
            token.Token
        );
    }

    private void CancelAndDisposeToken(string jobId)
    {
        if (_activeTasks.TryRemove(jobId, out var existingToken))
        {
            existingToken.Cancel();
            existingToken.Dispose();
        }
    }

    private DateTime AdvanceNext(DomainScheduledJob job)
    {
        var action = scheduledActionFactory.GetScheduledAction(job.Action);
        return action is SelfCreatingScheduledAction selfCreating ? selfCreating.NextRunAfter(job.Next) : job.Next + job.Interval;
    }

    private async Task SetNext(DomainScheduledJob job)
    {
        try
        {
            await context.Update(job.Id, x => x.Next, job.Next);
        }
        catch (Exception exception)
        {
            uksfLogger.LogError(exception);
        }
    }

    private bool IsCancelled(MongoObject job, CancellationTokenSource token)
    {
        if (token.IsCancellationRequested)
        {
            return true;
        }

        try
        {
            return context.GetSingle(job.Id) == null;
        }
        catch (Exception exception)
        {
            uksfLogger.LogError(exception);
            return false;
        }
    }

    private async Task ExecuteAction(DomainScheduledJob job)
    {
        var action = scheduledActionFactory.GetScheduledAction(job.Action);
        var parameters = job.ActionParameters == null ? null : JsonSerializer.Deserialize<object[]>(job.ActionParameters, DefaultJsonSerializerOptions.Options);
        await action.Run(parameters);
    }
}
