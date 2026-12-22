using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

public enum SyntheticRunEnd
{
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

    public SyntheticAdmission Begin(Func<string, LaunchedProcess> startMain) => _gate.TryAcquire(RunId, () => StartMain(startMain));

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
            if (MainExited) return SyntheticRunEnd.Exited;
        }

        return SyntheticRunEnd.TimedOut;
    }

    public Task EndAsync(Func<Task> afterExit = null)
    {
        lock (_lock) return _ended ??= Task.Run(() => ReleaseWhenGoneAsync(afterExit));
    }

    private void StartMain(Func<string, LaunchedProcess> start)
    {
        var units = _gate.Units;
        if (units is null)
        {
            if (OwnedProcesses.Held(start(null)) is { } held)
            {
                lock (_lock) _processes.Add(held);
            }

            return;
        }

        start(units.Main);
    }

    private async Task ReleaseWhenGoneAsync(Func<Task> afterExit)
    {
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
