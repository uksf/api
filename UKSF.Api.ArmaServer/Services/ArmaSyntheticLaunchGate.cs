using Microsoft.Extensions.Options;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

public sealed class ArmaSyntheticLaunchGate : IArmaSyntheticLaunchGate
{
    private static readonly TimeSpan HostLockWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AcceptanceWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AcceptancePoll = TimeSpan.FromMilliseconds(50);

    private readonly string _hostLockPath;
    private readonly TimeSpan _hostLockWait;
    private readonly TimeSpan _acceptanceWait;
    private readonly IUksfLogger _logger;
    private readonly Lock _lock = new();
    private bool _open;
    private string _held;

    public ArmaSyntheticLaunchGate(IProcessUtilities processUtilities, IOptions<AppSettings> options, IUksfLogger logger) : this(
        processUtilities.Units,
        options.Value.Environment,
        options.Value.SyntheticLockPath,
        HostLockWait,
        logger
    ) { }

    internal ArmaSyntheticLaunchGate(
        LaunchUnits units,
        string environment,
        string hostLockPath,
        TimeSpan hostLockWait,
        IUksfLogger logger,
        TimeSpan? acceptanceWait = null
    )
    {
        Units = units is null ? null : new SyntheticUnits(units, environment);
        _hostLockPath = hostLockPath;
        _hostLockWait = hostLockWait;
        _acceptanceWait = acceptanceWait ?? AcceptanceWait;
        _logger = logger;
    }

    public SyntheticUnits Units { get; }

    public string CurrentRunId
    {
        get
        {
            lock (_lock) return _held;
        }
    }

    public SyntheticAdmission TryAcquire(string runId, Action launchMain)
    {
        lock (_lock)
        {
            if (!_open) return SyntheticAdmission.Unavailable;
            if (_held is not null) return SyntheticAdmission.Busy;
            if (Units is null) return Admit(runId, launchMain);
            if (!Units.Available)
            {
                _logger.LogWarning("Synthetic launches need the uksf-arma@ unit template, which is not installed");
                return SyntheticAdmission.Unavailable;
            }

            using var hostLock = TakeHostLock();
            if (hostLock is null) return SyntheticAdmission.Unavailable;

            return Units.LiveOnHost() switch
            {
                null           => SyntheticAdmission.Unavailable,
                { Count: > 0 } => SyntheticAdmission.Busy,
                _              => Admit(runId, () => StartUntilAccepted(Units.Main, launchMain))
            };
        }
    }

    public bool TryStartHeadlessClient(string runId, string unit, Action start)
    {
        lock (_lock)
        {
            if (_held != runId) return false;
            using var hostLock = TakeHostLock();
            if (hostLock is null || !Units.MainActive || Units.LivePeers() is not { Count: 0 }) return false;
            StartUntilAccepted(unit, start);
            return true;
        }
    }

    public void Release(string runId)
    {
        lock (_lock)
        {
            if (_held == runId) _held = null;
        }
    }

    public void Open()
    {
        lock (_lock) _open = true;
    }

    private SyntheticAdmission Admit(string runId, Action launchMain)
    {
        _held = runId;
        launchMain();
        return SyntheticAdmission.Acquired;
    }

    private void StartUntilAccepted(string unit, Action start)
    {
        try
        {
            start();
        }
        catch (TimeoutException)
        {
            var deadline = DateTime.UtcNow + _acceptanceWait;
            LaunchUnitState state;
            while ((state = Units.Query(unit)) == LaunchUnitState.Unknown && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(AcceptancePoll);
            }

            if (state == LaunchUnitState.Unknown)
            {
                _logger.LogWarning($"Synthetic unit {unit} remained unknown after {_acceptanceWait.TotalSeconds:0.#} s; releasing host lock");
            }

            throw;
        }
    }

    private FileStream TakeHostLock()
    {
        var deadline = DateTime.UtcNow + _hostLockWait;
        while (true)
        {
            try
            {
                return new FileStream(_hostLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline && File.Exists(_hostLockPath))
            {
                Thread.Sleep(50);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogError($"Synthetic host lock {_hostLockPath} could not be taken", exception);
                return null;
            }
        }
    }
}
