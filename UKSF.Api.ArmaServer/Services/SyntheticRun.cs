using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

public sealed class SyntheticRun
{
    private readonly IArmaSyntheticLaunchGate _gate;
    private readonly IProcessUtilities _processUtilities;
    private readonly IUksfLogger _logger;
    private readonly int _pollMs;
    private readonly string _owner;
    private readonly Action _beforeRelease;
    private readonly Lock _lock = new();
    private readonly List<TrackedProcess> _processes = [];
    private readonly Lazy<Task> _ended;
    private int _spawning;
    private bool _closed;

    private SyntheticRun(
        string runId,
        IArmaSyntheticLaunchGate gate,
        IProcessUtilities processUtilities,
        IUksfLogger logger,
        int pollMs,
        string owner,
        Action beforeRelease
    )
    {
        RunId = runId;
        _gate = gate;
        _processUtilities = processUtilities;
        _logger = logger;
        _pollMs = pollMs;
        _owner = owner;
        _beforeRelease = beforeRelease;
        _ended = new Lazy<Task>(ReleaseWhenGoneAsync);
    }

    public string RunId { get; }

    public static SyntheticRun TryBegin(
        string runId,
        IArmaSyntheticLaunchGate gate,
        IProcessUtilities processUtilities,
        IUksfLogger logger,
        int pollMs,
        string owner,
        Action beforeRelease = null
    ) =>
        gate.TryAcquire(runId) ? new SyntheticRun(runId, gate, processUtilities, logger, pollMs, owner, beforeRelease) : null;

    public IReadOnlyList<TrackedProcess> Processes
    {
        get
        {
            lock (_lock) return [.. _processes];
        }
    }

    public bool TrySpawn(Func<LaunchedProcess> start)
    {
        lock (_lock)
        {
            if (_closed) return false;
            _spawning++;
        }

        try
        {
            var held = OwnedProcesses.Held(start());
            if (held is not null)
            {
                lock (_lock) _processes.Add(held);
            }

            return true;
        }
        finally
        {
            lock (_lock) _spawning--;
        }
    }

    public Task EndAsync()
    {
        lock (_lock) _closed = true;
        return _ended.Value;
    }

    private bool Spawning
    {
        get
        {
            lock (_lock) return _spawning > 0;
        }
    }

    private async Task ReleaseWhenGoneAsync()
    {
        while (Spawning) await Task.Delay(_pollMs);
        var processes = Processes;
        Signal(processes);
        await OwnedProcesses.WaitUntilGoneAsync(processes, _pollMs, _logger, _owner);
        try
        {
            _beforeRelease?.Invoke();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception);
        }

        _gate.Release();
    }

    private void Signal(IEnumerable<TrackedProcess> processes)
    {
        foreach (var tracked in processes)
        {
            try
            {
                _processUtilities.KillOwned(tracked);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception);
            }
        }
    }
}
