using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Services;

public class GameDataExportService : IGameDataExportService
{
    private const int DefaultPollMs = 2000;
    private const int DefaultTimeoutSeconds = 1200;
    private const int FileSanityFloorBytes = 1024;

    private readonly IGameDataExportProcessLauncher _launcher;
    private readonly IGameDataExportsContext _context;
    private readonly IProcessUtilities _processUtilities;
    private readonly IVariablesService _variablesService;
    private readonly IUksfLogger _logger;
    private readonly IArmaSyntheticLaunchGate _gate;
    private readonly int _pollMs;
    private readonly int _timeoutSeconds;

    private CurrentRun _current;

    private record CurrentRun(string RunId, int ProcessId, GameDataExportLaunchResult Launch, DateTime StartedAt, GameDataExportStatus Status);

    public GameDataExportService(
        IGameDataExportProcessLauncher launcher,
        IGameDataExportsContext context,
        IProcessUtilities processUtilities,
        IVariablesService variablesService,
        IUksfLogger logger,
        IArmaSyntheticLaunchGate gate
    ) : this(launcher, context, processUtilities, variablesService, logger, gate, DefaultPollMs, DefaultTimeoutSeconds) { }

    internal GameDataExportService(
        IGameDataExportProcessLauncher launcher,
        IGameDataExportsContext context,
        IProcessUtilities processUtilities,
        IVariablesService variablesService,
        IUksfLogger logger,
        IArmaSyntheticLaunchGate gate,
        int pollMs,
        int timeoutSeconds
    )
    {
        _launcher = launcher;
        _context = context;
        _processUtilities = processUtilities;
        _variablesService = variablesService;
        _logger = logger;
        _gate = gate;
        _pollMs = pollMs;
        _timeoutSeconds = timeoutSeconds;
    }

    public TriggerResult Trigger(string modpackVersion)
    {
        var runId = Guid.NewGuid().ToString();
        var marker = GameDataExportProcessLauncher.ProfileName(runId);
        var admission = SyntheticRun.TryBegin(runId, marker, _gate, _processUtilities, _logger, _pollMs, "Game data export", out var run);
        if (admission != SyntheticAdmission.Acquired)
        {
            var outcome = admission == SyntheticAdmission.Busy ? TriggerOutcome.AlreadyRunning : TriggerOutcome.Unavailable;
            return new TriggerResult(outcome, _gate.CurrentRunId ?? "");
        }

        try
        {
            GameDataExportLaunchResult launch = null;
            run.TrySpawn(unit =>
                {
                    launch = _launcher.Launch(runId, modpackVersion, unit);
                    return new LaunchedProcess(launch.ProcessId, launch.Tracked);
                }
            );
            var current = new CurrentRun(runId, launch.ProcessId, launch, DateTime.UtcNow, GameDataExportStatus.Running);
            Volatile.Write(ref _current, current);
            var record = new DomainGameDataExport
            {
                RunId = runId,
                ModpackVersion = modpackVersion,
                GameVersion = "unknown",
                TriggeredAt = current.StartedAt,
                Status = GameDataExportStatus.Running
            };
            _context.Add(record).GetAwaiter().GetResult();
            _ = Task.Run(() => RunWatcherAsync(run, current, record, launch));
            return new TriggerResult(TriggerOutcome.Started, runId);
        }
        catch
        {
            _ = run.EndAsync();
            throw;
        }
    }

    public GameDataExportStatusResponse GetStatus()
    {
        var current = Volatile.Read(ref _current);
        return current is null
            ? new GameDataExportStatusResponse("", GameDataExportStatus.Pending, null)
            : new GameDataExportStatusResponse(current.RunId, current.Status, current.StartedAt);
    }

    private async Task RunWatcherAsync(SyntheticRun run, CurrentRun current, DomainGameDataExport record, GameDataExportLaunchResult launch)
    {
        var (status, failureDetail) = await AwaitExitAsync(run.Processes.FirstOrDefault());
        await run.EndAsync(() => FinishAsync(current, record, launch, status, failureDetail));
    }

    private async Task<(GameDataExportStatus Status, string FailureDetail)> AwaitExitAsync(TrackedProcess export)
    {
        var deadline = DateTime.UtcNow.AddSeconds(_timeoutSeconds);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(_pollMs);
                if (OwnedProcesses.Probe(export) == OwnedProcessState.Gone)
                {
                    return (GameDataExportStatus.Success, null);
                }
            }

            return (GameDataExportStatus.FailedTimeout, $"Export did not complete within {_timeoutSeconds} s.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex);
            return (GameDataExportStatus.FailedLaunch, ex.Message);
        }
    }

    private async Task FinishAsync(
        CurrentRun current,
        DomainGameDataExport record,
        GameDataExportLaunchResult launch,
        GameDataExportStatus provisionalStatus,
        string failureDetail = null
    )
    {
        var modpackVersion = record.ModpackVersion;
        var configRoot = _variablesService.GetVariable("SERVER_PATH_CONFIG_EXPORT").AsString();
        var settingsRoot = _variablesService.GetVariable("SERVER_PATH_SETTINGS_EXPORT").AsString();

        var specs = new[]
        {
            new FileSpec(launch.ConfigGlob, configRoot, $"config_{modpackVersion}.cpp", FileSanityFloorBytes, ValidateJson: false, ValidateConfigEnd: true),
            new FileSpec(launch.CbaSettingsGlob, settingsRoot, $"cba_settings_{modpackVersion}.sqf", MinBytes: 1, ValidateJson: false),
            new FileSpec(launch.CbaSettingsReferenceGlob, settingsRoot, $"cba_settings_reference_{modpackVersion}.json", MinBytes: 16, ValidateJson: true)
        };

        var results = specs.Select(s => CopyOne(launch.ExpectedOutputDirectory, s)).ToArray();
        var (configRes, settingsRes, refRes) = (results[0], results[1], results[2]);

        var truncatedSeen = results.Any(r => r.Truncated);
        var hasConfig = configRes.Copied;
        var hasSettings = settingsRes.Copied;
        var hasReference = refRes.Copied;
        var gameVersion = configRes.GameVersion ?? settingsRes.GameVersion ?? refRes.GameVersion ?? "unknown";

        var status = provisionalStatus switch
        {
            GameDataExportStatus.FailedLaunch                  => GameDataExportStatus.FailedLaunch,
            GameDataExportStatus.FailedTimeout                 => GameDataExportStatus.FailedTimeout,
            _ when truncatedSeen                               => GameDataExportStatus.FailedTruncated,
            _ when !hasConfig && !hasSettings && !hasReference => GameDataExportStatus.FailedNoOutput,
            _ when hasConfig && hasSettings && hasReference    => GameDataExportStatus.Success,
            _                                                  => GameDataExportStatus.PartialSuccess
        };

        record.GameVersion = gameVersion;
        record.CompletedAt = DateTime.UtcNow;
        record.Status = status;
        record.HasConfig = hasConfig;
        record.HasCbaSettings = hasSettings;
        record.HasCbaSettingsReference = hasReference;
        record.FailureDetail = failureDetail;
        await _context.Replace(record);
        Interlocked.CompareExchange(ref _current, current with { Status = status }, current);
        _logger.LogInfo($"GameDataExport run {current.RunId}: {status}{(failureDetail is null ? "" : " — " + failureDetail)}");
    }

    private record FileSpec(string Glob, string DestRoot, string DestName, int MinBytes, bool ValidateJson, bool ValidateConfigEnd = false);

    private record CopyResult(bool Copied, bool Truncated, string GameVersion);

    private static CopyResult CopyOne(string sourceDir, FileSpec spec)
    {
        if (!Directory.Exists(sourceDir)) return new CopyResult(false, false, null);

        var src = Directory.EnumerateFiles(sourceDir, spec.Glob).FirstOrDefault();
        if (src is null) return new CopyResult(false, false, null);

        var info = new FileInfo(src);
        if (info.Length < spec.MinBytes) return new CopyResult(false, true, null);

        Directory.CreateDirectory(spec.DestRoot);
        var dest = Path.Combine(spec.DestRoot, spec.DestName);
        File.Copy(src, dest, overwrite: true);

        if (spec.ValidateJson)
        {
            try
            {
                using var stream = File.OpenRead(dest);
                using var _ = System.Text.Json.JsonDocument.Parse(stream);
            }
            catch (System.Text.Json.JsonException)
            {
                File.Delete(dest);
                return new CopyResult(false, true, null);
            }
        }

        // A complete dump ends with a top-level "};"; a killed run stops mid-class.
        if (spec.ValidateConfigEnd && !EndsWithTopLevelClose(dest))
        {
            File.Delete(dest);
            return new CopyResult(false, true, null);
        }

        var name = Path.GetFileNameWithoutExtension(src);
        var parts = name.Split('_');
        var gameVersion = parts.Length >= 2 ? parts[1] : null;

        return new CopyResult(true, false, gameVersion);
    }

    private static bool EndsWithTopLevelClose(string path)
    {
        using var stream = File.OpenRead(path);
        var length = (int)Math.Min(64, stream.Length);
        stream.Seek(-length, SeekOrigin.End);
        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        var tail = System.Text.Encoding.UTF8.GetString(buffer).TrimEnd();
        return tail[(tail.LastIndexOf('\n') + 1)..] == "};";
    }
}
