using System.Collections.Concurrent;
using System.Text;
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
    private const int LogArrayCap = 10_000;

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
        try
        {
            var admission = run.Begin(unit =>
                {
                    _runs[runId] = run;
                    _context.Add(record).GetAwaiter().GetResult();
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

            if (launch.PendingHeadlessClients is { Count: > 0 })
            {
                _pendingHeadlessClients[runId] = launch;
            }

            _ = Task.Run(() => RunWatcherAsync(run, record, effectiveTimeout));

            return new DevRunTriggerResult(DevRunTriggerOutcome.Started, runId);
        }
        catch (InvalidModPathException ex)
        {
            _ = EndRunAsync(run);
            return new DevRunTriggerResult(DevRunTriggerOutcome.BadModPaths, runId, ex.MissingPaths);
        }
        catch
        {
            _ = EndRunAsync(run);
            throw;
        }
    }

    internal SyntheticRun RunOf(string runId) => _runs.GetValueOrDefault(runId);

    public DevRunStatusResponse GetStatus(string runId)
    {
        var record = _context.GetSingle(x => x.RunId == runId);
        if (record is null)
        {
            return null;
        }

        var resultPreview = record.Result is null ? null : record.Result[..Math.Min(256, record.Result.Length)];
        return new DevRunStatusResponse(record.RunId, record.Status, record.StartedAt, record.CompletedAt, resultPreview, record.FailureDetail);
    }

    public async Task AppendLogAsync(string runId, string line)
    {
        var record = _context.GetSingle(x => x.RunId == runId);
        if (record is null)
        {
            return;
        }

        if (record.Logs.Count >= LogArrayCap)
        {
            if (!record.LogsTruncated)
            {
                await _context.Update(record.Id, x => x.LogsTruncated, true);
            }

            return;
        }

        if (line == DevRunLauncher.MissionRunningLogLine)
        {
            LaunchPendingHeadlessClients(runId);
        }

        var truncatedLine = line.Length > LogLineMaxChars ? line[..4090] + "[...]" : line;
        record.Logs.Add(new DevRunLogEntry(DateTime.UtcNow, truncatedLine));
        await _context.Update(record.Id, x => x.Logs, record.Logs);
    }

    public async Task AppendResultAsync(string runId, string payload)
    {
        var record = _context.GetSingle(x => x.RunId == runId);
        if (record is null)
        {
            return;
        }

        var byteLen = Encoding.UTF8.GetByteCount(payload);
        if (byteLen > DiskResultBytesMax)
        {
            await SetStatusAsync(record, DevRunStatus.FailedTooLarge, $"Result {byteLen} B exceeds {DiskResultBytesMax} B cap.");
        }
        else if (byteLen <= InlineResultBytesMax)
        {
            await _context.Update(record.Id, x => x.Result, payload);
        }
        else
        {
            var storageRoot = _variablesService.GetVariable("SERVER_PATH_DEV_RUN_RESULTS").AsString();
            Directory.CreateDirectory(storageRoot);
            var filePath = Path.Combine(storageRoot, $"{runId}.txt");
            await File.WriteAllTextAsync(filePath, payload, Encoding.UTF8);
            await _context.Update(record.Id, x => x.ResultFilePath, filePath);
        }
    }

    public async Task FinishAsync(string runId)
    {
        var record = _context.GetSingle(x => x.RunId == runId);
        if (record is not null && record.Status == DevRunStatus.Running)
        {
            await _context.Update(record.Id, x => x.Status, DevRunStatus.Success);
            await _context.Update(record.Id, x => x.CompletedAt, (DateTime?)DateTime.UtcNow);
        }

        _pendingHeadlessClients.TryRemove(runId, out _);
        if (_runs.TryGetValue(runId, out var run))
        {
            run.Close();
        }
    }

    private async Task RunWatcherAsync(SyntheticRun run, DomainDevRun record, int timeoutSeconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(_pollMs);
                if (run.IsClosed)
                {
                    return;
                }

                if (run.MainExited)
                {
                    await FailIfRunningAsync(record.RunId, DevRunStatus.FailedNoOutput, "Process exited without signalling completion.");
                    return;
                }
            }

            await FailIfRunningAsync(record.RunId, DevRunStatus.FailedTimeout, $"Dev run did not complete within {timeoutSeconds} s.");
        }
        finally
        {
            await EndRunAsync(run);
        }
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

    private async Task FailIfRunningAsync(string runId, DevRunStatus status, string failureDetail)
    {
        var current = _context.GetSingle(x => x.RunId == runId);
        if (current?.Status == DevRunStatus.Running)
        {
            await SetStatusAsync(current, status, failureDetail);
        }
    }

    private async Task SetStatusAsync(DomainDevRun record, DevRunStatus status, string failureDetail = null)
    {
        await _context.Update(record.Id, x => x.Status, status);
        await _context.Update(record.Id, x => x.CompletedAt, (DateTime?)DateTime.UtcNow);
        if (failureDetail is not null)
        {
            await _context.Update(record.Id, x => x.FailureDetail, failureDetail);
        }
    }

    private void CleanUpArtifacts()
    {
        foreach (var failure in _launcher.CleanUpPreviousRuns())
        {
            _logger.LogWarning($"Dev run cleanup could not delete {failure}");
        }
    }
}
