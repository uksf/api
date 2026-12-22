using System.Collections.Concurrent;
using System.Text;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Services;

public partial class DevRunService : IDevRunService
{
    private const int DefaultPollMs = 2000;
    private const int DefaultTimeoutSeconds = 300;
    private const int MaxTimeoutSeconds = 900;
    private const int InlineResultBytesMax = 1_048_576;
    private const int DiskResultBytesMax = 14 * 1_048_576;
    private const int LogLineMaxChars = 4096;

    private readonly IDevRunLauncher _launcher;
    private readonly IDevRunsContext _context;
    private readonly IProcessUtilities _processUtilities;
    private readonly IArmaSyntheticLaunchGate _gate;
    private readonly IVariablesService _variablesService;
    private readonly IUksfLogger _logger;
    private readonly int _pollMs;
    private readonly int _defaultTimeoutSeconds;
    private readonly ConcurrentDictionary<string, SyntheticRun> _runs = new();
    private readonly ConcurrentDictionary<string, SyntheticLaunchResult> _pendingHeadlessClients = new();

    public DevRunService(
        IDevRunLauncher launcher,
        IDevRunsContext context,
        IProcessUtilities processUtilities,
        IArmaSyntheticLaunchGate gate,
        IVariablesService variablesService,
        IUksfLogger logger
    ) : this(launcher, context, processUtilities, gate, variablesService, logger, DefaultPollMs, DefaultTimeoutSeconds) { }

    internal DevRunService(
        IDevRunLauncher launcher,
        IDevRunsContext context,
        IProcessUtilities processUtilities,
        IArmaSyntheticLaunchGate gate,
        IVariablesService variablesService,
        IUksfLogger logger,
        int pollMs,
        int defaultTimeoutSeconds
    )
    {
        _launcher = launcher;
        _context = context;
        _processUtilities = processUtilities;
        _gate = gate;
        _variablesService = variablesService;
        _logger = logger;
        _pollMs = pollMs;
        _defaultTimeoutSeconds = defaultTimeoutSeconds;
    }

    public DevRunTriggerResult Trigger(string sqf, IReadOnlyList<string> mods, int? timeoutSeconds, string worldName = null, int headlessClients = 0)
    {
        var runId = Guid.NewGuid().ToString();
        var run = new SyntheticRun(runId, _gate, _processUtilities, _logger, _pollMs, "Dev run");
        var effectiveTimeout = Math.Min(timeoutSeconds ?? _defaultTimeoutSeconds, MaxTimeoutSeconds);
        var record = new DomainDevRun
        {
            RunId = runId,
            Sqf = sqf,
            Mods = mods,
            StartedAt = DateTime.UtcNow,
            Status = DevRunStatus.Running
        };
        SyntheticLaunchResult launch = null;
        var inserted = false;
        try
        {
            var admission = run.Begin(unit =>
                {
                    CleanUpArtifacts();
                    launch = _launcher.Launch(runId, sqf, mods, worldName, headlessClients, unit);
                    return launch.Server;
                }
            );
            if (admission != SyntheticAdmission.Acquired)
            {
                var outcome = admission == SyntheticAdmission.Busy ? DevRunTriggerOutcome.AlreadyRunning : DevRunTriggerOutcome.Unavailable;
                return new DevRunTriggerResult(outcome, _gate.CurrentRunId ?? "");
            }

            _runs[runId] = run;
            _context.Add(record).GetAwaiter().GetResult();
            inserted = true;

            if (launch.PendingHeadlessClients is { Count: > 0 })
            {
                _pendingHeadlessClients[runId] = launch;
            }

            _ = Task.Run(() => RunWatcherAsync(run, record, effectiveTimeout));

            return new DevRunTriggerResult(DevRunTriggerOutcome.Started, runId);
        }
        catch (Exception ex)
        {
            if (launch is null && ex is not TimeoutException)
            {
                AbandonUnstarted(run, record, ex);
            }
            else
            {
                FailLaunch(run, inserted, ex);
            }

            if (ex is InvalidModPathException invalid)
            {
                return new DevRunTriggerResult(DevRunTriggerOutcome.BadModPaths, runId, invalid.MissingPaths);
            }

            throw;
        }
    }

    internal SyntheticRun RunOf(string runId) => _runs.GetValueOrDefault(runId);

    public DevRunStatusResponse GetStatus(string runId) => _context.StatusOf(runId);

    public async Task AppendResultAsync(string runId, string payload)
    {
        var byteLen = Encoding.UTF8.GetByteCount(payload);
        if (byteLen > DiskResultBytesMax)
        {
            await CompleteAsync(runId, DevRunStatus.FailedTooLarge, $"Result {byteLen} B exceeds {DiskResultBytesMax} B cap.");
        }
        else if (byteLen <= InlineResultBytesMax)
        {
            await _context.UpdateIfMatched(x => x.RunId == runId, Builders<DomainDevRun>.Update.Set(x => x.Result, payload));
        }
        else if (_context.FindFirst(x => x.RunId == runId) is not null)
        {
            var storageRoot = _variablesService.GetVariable("SERVER_PATH_DEV_RUN_RESULTS").AsString();
            Directory.CreateDirectory(storageRoot);
            var filePath = Path.Combine(storageRoot, $"{runId}.txt");
            await File.WriteAllTextAsync(filePath, payload, Encoding.UTF8);
            await _context.UpdateIfMatched(x => x.RunId == runId, Builders<DomainDevRun>.Update.Set(x => x.ResultFilePath, filePath));
        }
    }

    public async Task FinishAsync(string runId, string failureReason = null)
    {
        try
        {
            if (failureReason is not null)
            {
                await CompleteAsync(runId, DevRunStatus.FailedNoOutput, failureReason);
            }
            else if (!await CompleteWithResultAsync(runId))
            {
                await CompleteAsync(runId, DevRunStatus.FailedNoOutput, NoResultDetail);
            }
        }
        finally
        {
            _pendingHeadlessClients.TryRemove(runId, out _);
            if (_runs.TryGetValue(runId, out var run))
            {
                run.Close();
            }
        }
    }

    private async Task RunWatcherAsync(SyntheticRun run, DomainDevRun record, int timeoutSeconds)
    {
        try
        {
            switch (await run.WatchAsync(timeoutSeconds))
            {
                case SyntheticRunEnd.Exited:
                    await CompleteAsync(record.RunId, DevRunStatus.FailedNoOutput, "Process exited without signalling completion."); break;
                case SyntheticRunEnd.TimedOut:
                    await CompleteAsync(record.RunId, DevRunStatus.FailedTimeout, $"Dev run did not complete within {timeoutSeconds} s."); break;
            }
        }
        finally
        {
            await EndRunAsync(run);
        }
    }

    private void AbandonUnstarted(SyntheticRun run, DomainDevRun record, Exception exception)
    {
        _runs.TryRemove(run.RunId, out _);
        try
        {
            _context.Add(record).GetAwaiter().GetResult();
            CompleteAsync(run.RunId, DevRunStatus.FailedLaunch, exception.Message).GetAwaiter().GetResult();
        }
        catch (Exception statusWriteError)
        {
            _logger.LogError($"Dev run {run.RunId} could not record its failed launch", statusWriteError);
        }

        _gate.Release(run.RunId);
    }

    private void FailLaunch(SyntheticRun run, bool inserted, Exception exception)
    {
        try
        {
            if (inserted)
            {
                CompleteAsync(run.RunId, DevRunStatus.FailedLaunch, exception.Message).GetAwaiter().GetResult();
            }
        }
        catch (Exception statusWriteError)
        {
            _logger.LogError($"Dev run {run.RunId} could not record its failed launch", statusWriteError);
        }

        _ = EndRunAsync(run);
    }

    private Task EndRunAsync(SyntheticRun run) =>
        run.EndAsync(() =>
            {
                _runs.TryRemove(run.RunId, out _);
                _pendingHeadlessClients.TryRemove(run.RunId, out _);
                CleanUpArtifacts();
                return Task.CompletedTask;
            }
        );

    private void CleanUpArtifacts()
    {
        foreach (var failure in _launcher.CleanUpPreviousRuns())
        {
            _logger.LogWarning($"Dev run cleanup could not delete {failure}");
        }
    }
}
