using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Services;

public sealed class ArmaSyntheticLaunchGate : IArmaSyntheticLaunchGate
{
    private const int DefaultRetryMs = 2000;

    private readonly ISyntheticOccupancyContext _occupancy;
    private readonly IUksfLogger _logger;
    private readonly int _retryMs;
    private readonly Lock _lock = new();
    private bool _open;
    private DomainSyntheticOccupancy _held;

    public ArmaSyntheticLaunchGate(ISyntheticOccupancyContext occupancy, IUksfLogger logger) : this(occupancy, logger, DefaultRetryMs) { }

    internal ArmaSyntheticLaunchGate(ISyntheticOccupancyContext occupancy, IUksfLogger logger, int retryMs)
    {
        _occupancy = occupancy;
        _logger = logger;
        _retryMs = retryMs;
    }

    public string CurrentRunId
    {
        get
        {
            lock (_lock) return _held?.RunId;
        }
    }

    public SyntheticAdmission TryAcquire(string runId, string marker)
    {
        lock (_lock)
        {
            if (!_open) return SyntheticAdmission.Unavailable;
            if (_held is not null) return SyntheticAdmission.Busy;

            var record = new DomainSyntheticOccupancy { RunId = runId, Marker = marker };
            try
            {
                _occupancy.Add(record).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                _logger.LogError(exception);
                return SyntheticAdmission.Unavailable;
            }

            _held = record;
            return SyntheticAdmission.Acquired;
        }
    }

    public void HoldUnit(string runId, string unit)
    {
        lock (_lock)
        {
            if (_held?.RunId != runId) throw new InvalidOperationException($"Synthetic run {runId} does not hold the launch slot");

            _occupancy.Update(_held.Id, x => x.Units, [.. _held.Units, unit]).GetAwaiter().GetResult();
            _held.Units.Add(unit);
        }
    }

    public void Register(string runId, TrackedProcess process)
    {
        lock (_lock)
        {
            if (_held?.RunId != runId) return;

            _held.Processes.Add(process);
            try
            {
                _occupancy.Update(_held.Id, x => x.Processes, [.. _held.Processes]).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                _logger.LogError(exception);
            }
        }
    }

    public async Task ReleaseAsync(string runId)
    {
        var logged = false;
        await SyntheticBackoff.UntilAsync(
            async () =>
            {
                try
                {
                    await _occupancy.DeleteMany(x => x.RunId == runId);
                    return true;
                }
                catch (Exception exception)
                {
                    if (!logged) _logger.LogError(exception);
                    logged = true;
                    return false;
                }
            },
            _retryMs
        );

        lock (_lock)
        {
            if (_held?.RunId == runId) _held = null;
        }
    }

    public void Open()
    {
        lock (_lock) _open = true;
    }
}
