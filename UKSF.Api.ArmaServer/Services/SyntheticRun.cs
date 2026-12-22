using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

public enum SyntheticRunEnd
{
    Closed,
    Exited,
    TimedOut
}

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
    private int _spawned;
    private bool _closed;

    public SyntheticRun(string runId, IArmaSyntheticLaunchGate gate, IProcessUtilities processUtilities, IUksfLogger logger, int pollMs, string owner)
    {
        RunId = runId;
        _gate = gate;
        _processUtilities = processUtilities;
        _logger = logger;
        _pollMs = pollMs;
        _owner = owner;
    }

    public string RunId { get; }

    public SyntheticAdmission Begin(Func<string, LaunchedProcess> startMain) => _gate.TryAcquire(RunId, () => TrySpawn(startMain));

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

    private volatile bool _teardownWaitingOnSpawn;

    internal bool TeardownWaitingOnSpawn => _teardownWaitingOnSpawn;

    public IReadOnlyList<TrackedProcess> Processes
    {
        get
        {
            lock (_lock) return [.. _processes];
        }
    }

    public bool MainExited =>
        _gate.Units is { } units ? units.MainState == LaunchUnitState.Gone : OwnedProcesses.Probe(Processes.FirstOrDefault()) == OwnedProcessState.Gone;

    public async Task<SyntheticRunEnd> WatchAsync(int timeoutSeconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(_pollMs);
            if (IsClosed) return SyntheticRunEnd.Closed;
            if (MainExited) return SyntheticRunEnd.Exited;
        }

        return SyntheticRunEnd.TimedOut;
    }

    public bool TrySpawn(Func<string, LaunchedProcess> start)
    {
        int index;
        lock (_lock)
        {
            if (_closed) return false;
            _spawning++;
            index = _spawned++;
        }

        try
        {
            var units = _gate.Units;
            if (units is null)
            {
                if (OwnedProcesses.Held(start(null)) is { } held)
                {
                    lock (_lock) _processes.Add(held);
                }

                return true;
            }

            if (index == 0)
            {
                start(units.Main);
                return true;
            }

            var unit = units.HeadlessClient(index - 1);
            return _gate.TryStartHeadlessClient(RunId, unit, () => start(unit));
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
        while (Spawning)
        {
            _teardownWaitingOnSpawn = true;
            await Task.Delay(_pollMs);
        }

        if (_gate.Units is { } units)
        {
            await units.StopOwnAsync(_pollMs, _logger, _owner);
        }
        else
        {
            var processes = Processes;
            Signal(processes);
            await OwnedProcesses.WaitUntilGoneAsync(processes, _pollMs, _logger, _owner);
        }

        try
        {
            if (afterExit is not null) await afterExit();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception);
        }

        _gate.Release(RunId);
    }

    private void Signal(IEnumerable<TrackedProcess> processes)
    {
        foreach (var tracked in processes)
        {
            try
            {
                using var process = _processUtilities.KillOwned(tracked);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception);
            }
        }
    }
}
