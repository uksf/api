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
    private readonly Lock _lock = new();
    private readonly List<TrackedProcess> _processes = [];
    private Task _ended;
    private int _spawning;
    private bool _closed;

    private SyntheticRun(string runId, IArmaSyntheticLaunchGate gate, IProcessUtilities processUtilities, IUksfLogger logger, int pollMs, string owner)
    {
        RunId = runId;
        _gate = gate;
        _processUtilities = processUtilities;
        _logger = logger;
        _pollMs = pollMs;
        _owner = owner;
    }

    public string RunId { get; }

    public static SyntheticAdmission TryBegin(
        string runId,
        string marker,
        IArmaSyntheticLaunchGate gate,
        IProcessUtilities processUtilities,
        IUksfLogger logger,
        int pollMs,
        string owner,
        out SyntheticRun run
    )
    {
        var admission = gate.TryAcquire(runId, marker);
        run = admission == SyntheticAdmission.Acquired ? new SyntheticRun(runId, gate, processUtilities, logger, pollMs, owner) : null;
        return admission;
    }

    public static SyntheticRun Recovered(
        string runId,
        IEnumerable<TrackedProcess> processes,
        IArmaSyntheticLaunchGate gate,
        IProcessUtilities processUtilities,
        IUksfLogger logger,
        int pollMs
    )
    {
        var run = new SyntheticRun(runId, gate, processUtilities, logger, pollMs, "Interrupted synthetic run");
        run._processes.AddRange(processes.Where(x => x is not null));
        return run;
    }

    public bool IsClosed
    {
        get
        {
            lock (_lock) return _closed;
        }
    }

    public void Close()
    {
        lock (_lock) _closed = true;
    }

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
                _gate.Register(RunId, held);
            }

            return true;
        }
        finally
        {
            lock (_lock) _spawning--;
        }
    }

    public Task EndAsync(Func<Task> afterExit = null)
    {
        lock (_lock)
        {
            _closed = true;
            return _ended ??= Task.Run(() => ReleaseWhenGoneAsync(afterExit));
        }
    }

    private bool Spawning
    {
        get
        {
            lock (_lock) return _spawning > 0;
        }
    }

    private async Task ReleaseWhenGoneAsync(Func<Task> afterExit)
    {
        while (Spawning) await Task.Delay(_pollMs);
        var processes = Processes;
        Signal(processes);
        await OwnedProcesses.WaitUntilGoneAsync(processes, _pollMs, _logger, _owner);
        try
        {
            if (afterExit is not null) await afterExit();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception);
        }

        await _gate.ReleaseAsync(RunId);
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
