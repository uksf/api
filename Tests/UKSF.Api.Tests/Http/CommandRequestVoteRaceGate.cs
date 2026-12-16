using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestVoteGate
{
    public int ReadTarget { get; set; } = int.MaxValue;
    public int PauseAfterWrite { get; set; } = -1;
    public bool PauseFirstApply { get; set; }
    public bool ThrowNextApply { get; set; }
    public bool ThrowOnLaterApply { get; set; }
    public int Reads;
    public int Writes;
    public int Applies;
    public int Effects;
    public TaskCompletionSource BothRead { get; private set; } = Ready();
    public TaskCompletionSource WritePaused { get; private set; } = Ready();
    public TaskCompletionSource ReleaseWrite { get; private set; } = Ready();
    public TaskCompletionSource ApplyPaused { get; private set; } = Ready();
    public TaskCompletionSource ReleaseApply { get; private set; } = Ready();

    public void Reset()
    {
        Reads = 0;
        Writes = 0;
        Applies = 0;
        Effects = 0;
        ReadTarget = int.MaxValue;
        PauseAfterWrite = -1;
        PauseFirstApply = false;
        ThrowNextApply = false;
        ThrowOnLaterApply = false;
        BothRead = Ready();
        WritePaused = Ready();
        ReleaseWrite = Ready();
        ApplyPaused = Ready();
        ReleaseApply = Ready();
    }

    public void NoteRead()
    {
        if (ReadTarget == int.MaxValue)
        {
            return;
        }

        if (Interlocked.Increment(ref Reads) >= ReadTarget)
        {
            BothRead.TrySetResult();
        }
    }

    public async Task WaitForReads()
    {
        if (ReadTarget == int.MaxValue)
        {
            return;
        }

        await Wait(BothRead, "both reviews did not read the open request before either write");
    }

    public async Task AfterWrite()
    {
        if (Interlocked.Increment(ref Writes) != PauseAfterWrite)
        {
            return;
        }

        WritePaused.TrySetResult();
        await Wait(ReleaseWrite, "paused review write was not released");
    }

    public async Task<bool> EnterApply(Func<Task> apply)
    {
        var call = Interlocked.Increment(ref Applies);
        if (ThrowNextApply)
        {
            ThrowNextApply = false;
            throw new InvalidOperationException($"apply #{call} failed");
        }

        if (call > 1 && ThrowOnLaterApply)
        {
            throw new InvalidOperationException($"later apply #{call} must not run");
        }

        if (call == 1 && PauseFirstApply)
        {
            await apply();
            Interlocked.Increment(ref Effects);
            ApplyPaused.TrySetResult();
            await Wait(ReleaseApply, "paused apply was not released");
            return true;
        }

        await apply();
        Interlocked.Increment(ref Effects);
        return true;
    }

    private static async Task Wait(TaskCompletionSource source, string reason)
    {
        var completed = await Task.WhenAny(source.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        if (completed != source.Task)
        {
            throw new TimeoutException(reason);
        }
    }

    private static TaskCompletionSource Ready()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

public class GatedCommandRequestContext : DispatchProxy
{
    public ICommandRequestContext Inner { get; set; }
    public CommandRequestVoteGate Gate { get; set; }

    protected override object Invoke(MethodInfo targetMethod, object[] args)
    {
        if (targetMethod.Name == nameof(ICommandRequestContext.GetSingle) && args is [string])
        {
            var document = (DomainCommandRequest)targetMethod.Invoke(Inner, args);
            Gate.NoteRead();
            return document;
        }

        if (targetMethod.Name == nameof(ICommandRequestContext.UpdateIfOpen))
        {
            return GateDocument(targetMethod, args);
        }

        if (targetMethod.Name == nameof(ICommandRequestContext.FindAndUpdate))
        {
            return GateBool(targetMethod, args);
        }

        if (targetMethod.Name == nameof(ICommandRequestContext.Update) && args is [string, _])
        {
            return GateUpdate((Task)targetMethod.Invoke(Inner, args));
        }

        return targetMethod.Invoke(Inner, args);
    }

    private async Task GateUpdate(Task update)
    {
        await update;
        await Gate.AfterWrite();
    }

    private async Task<DomainCommandRequest> GateDocument(MethodInfo targetMethod, object[] args)
    {
        await Gate.WaitForReads();
        var updated = await (Task<DomainCommandRequest>)targetMethod.Invoke(Inner, args);
        await Gate.AfterWrite();
        return updated;
    }

    private async Task<bool> GateBool(MethodInfo targetMethod, object[] args)
    {
        await Gate.WaitForReads();
        var matched = await (Task<bool>)targetMethod.Invoke(Inner, args);
        await Gate.AfterWrite();
        return matched;
    }
}

public sealed class GatedLoaService(LoaService inner, CommandRequestVoteGate gate) : ILoaService
{
    public System.Collections.Generic.IEnumerable<DomainLoa> Get(System.Collections.Generic.List<string> ids) => inner.Get(ids);

    public Task<string> Add(UKSF.Api.Models.Request.CreateLoaRequest createLoaRequest, string recipient, string reason) =>
        inner.Add(createLoaRequest, recipient, reason);

    public async Task SetLoaState(string id, LoaReviewState state)
    {
        await gate.EnterApply(() => inner.SetLoaState(id, state));
    }

    public bool IsLoaCovered(string id, DateTime eventStart) => inner.IsLoaCovered(id, eventStart);
}
