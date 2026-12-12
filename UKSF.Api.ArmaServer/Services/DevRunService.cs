using System.Diagnostics;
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

public class DevRunService : IDevRunService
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
    private readonly ConcurrentDictionary<string, IReadOnlyList<int>> _activePids = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<ProcessLaunch>> _pendingHeadlessClients = new();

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
        if (!_gate.TryAcquire(runId))
        {
            return new DevRunTriggerResult(DevRunTriggerOutcome.AlreadyRunning, _gate.CurrentRunId ?? "");
        }

        try
        {
            var effectiveTimeout = Math.Min(timeoutSeconds ?? _defaultTimeoutSeconds, MaxTimeoutSeconds);

            var record = new DomainDevRun
            {
                RunId = runId,
                Sqf = sqf,
                Mods = mods,
                StartedAt = DateTime.UtcNow,
                Status = DevRunStatus.Running
            };
            _context.Add(record).GetAwaiter().GetResult();

            CleanUpArtifacts();

            var launch = _launcher.Launch(runId, sqf, mods, worldName, headlessClients);
            _activePids[runId] = [launch.ProcessId];
            RecordProcessesAsync(record.Id, [launch.ProcessId]).GetAwaiter().GetResult();
            if (launch.PendingHeadlessClients is { Count: > 0 } pendingHeadlessClients)
            {
                _pendingHeadlessClients[runId] = pendingHeadlessClients;
            }

            _ = Task.Run(() => RunWatcherAsync(launch, record, effectiveTimeout));

            return new DevRunTriggerResult(DevRunTriggerOutcome.Started, runId);
        }
        catch (InvalidModPathException ex)
        {
            _gate.Release();
            return new DevRunTriggerResult(DevRunTriggerOutcome.BadModPaths, runId, ex.MissingPaths);
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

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
            await LaunchPendingHeadlessClientsAsync(runId, record.Id);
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

        if (_activePids.TryRemove(runId, out var pids))
        {
            KillProcesses(pids);
            return;
        }

        if (_gate.CurrentRunId == runId)
        {
            _gate.Release();
        }
    }

    private async Task RunWatcherAsync(SyntheticLaunchResult launch, DomainDevRun record, int timeoutSeconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(_pollMs);

                if (_processUtilities.IsProcessAlive(launch.ProcessId))
                {
                    continue;
                }

                KillProcesses(ActivePids(record.RunId).Where(pid => pid != launch.ProcessId));

                var current = _context.GetSingle(x => x.RunId == record.RunId);
                if (current?.Status == DevRunStatus.Running)
                {
                    await SetStatusAsync(current, DevRunStatus.FailedNoOutput, "Process exited without signalling completion.");
                }

                return;
            }

            KillProcesses(ActivePids(record.RunId));

            var afterKill = _context.GetSingle(x => x.RunId == record.RunId);
            if (afterKill?.Status == DevRunStatus.Running)
            {
                await SetStatusAsync(afterKill, DevRunStatus.FailedTimeout, $"Dev run did not complete within {timeoutSeconds} s.");
            }
        }
        finally
        {
            _activePids.TryRemove(record.RunId, out _);
            _pendingHeadlessClients.TryRemove(record.RunId, out _);
            CleanUpArtifacts();
            _gate.Release();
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

    private IReadOnlyList<int> ActivePids(string runId) => _activePids.TryGetValue(runId, out var pids) ? pids : [];

    private async Task LaunchPendingHeadlessClientsAsync(string runId, string recordId)
    {
        if (!_pendingHeadlessClients.TryRemove(runId, out var headlessClients) || !_activePids.ContainsKey(runId))
        {
            return;
        }

        var launched = headlessClients.Select(x => _processUtilities.LaunchManagedProcess(
                                                  x.Executable,
                                                  x.Arguments,
                                                  ProcessPriorityClass.Normal,
                                                  UKSF.Api.ArmaServer.Telemetry.TelemetryLaunchSession.EnvironmentFor(x.Executable)
                                              )
                                      )
                                      .ToList();
        _activePids.AddOrUpdate(runId, launched, (_, existing) => [.. existing, .. launched]);
        await RecordProcessesAsync(recordId, launched);
    }

    private Task RecordProcessesAsync(string recordId, IEnumerable<int> processIds)
    {
        var tracked = processIds.Select(_processUtilities.Track).Where(process => process is not null).ToList();
        return _context.Update(recordId, Builders<DomainDevRun>.Update.PushEach(x => x.Processes, tracked));
    }

    private void KillProcesses(IEnumerable<int> pids)
    {
        foreach (var pid in pids)
        {
            try
            {
                var process = _processUtilities.FindProcessById(pid);
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex);
            }
        }
    }
}
