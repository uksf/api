using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Telemetry;

public readonly record struct LaunchedProcess(int ProcessId, TrackedProcess Tracked);

public sealed class TelemetryLaunch
{
    private readonly string _launchId = Guid.NewGuid().ToString("N");
    private readonly string _serverId;
    private readonly TelemetryService _service;

    internal TelemetryLaunch(TelemetryService service, string serverId, string spoolRoot)
    {
        _service = service;
        _serverId = serverId;
        SpoolRoot = spoolRoot;
    }

    public string SpoolRoot { get; }

    public static TelemetryLaunch Without(string serverId, string executable) => new(null, serverId, null);

    public LaunchedProcess Start(
        IProcessUtilities processes,
        string executable,
        string arguments,
        ProcessPriorityClass priority,
        string slot,
        string unit = null
    )
    {
        var environment = SpoolRoot is null ? null : new Dictionary<string, string> { ["UKSF_TELEMETRY_DIR"] = SpoolRoot };
        var decorated = Decorate(arguments, slot);
        if (SpoolRoot is not null && processes.Units is { Available: true } units)
        {
            unit ??= LaunchUnits.NewUnit(DateTime.Now);
            _service.Launches.Save(NewRecord(slot, unit));
            var unitProcessId = units.Launch(unit, executable, decorated, priority, DateTime.Now, environment);
            return new LaunchedProcess(unitProcessId, OwnedProcesses.Track(unitProcessId));
        }

        var processId = unit is null
            ? processes.LaunchManagedProcess(executable, decorated, priority, environment)
            : processes.Units.Launch(unit, executable, decorated, priority, DateTime.Now, environment);
        var tracked = OwnedProcesses.Track(processId);
        Record(slot, processId, tracked);
        return new LaunchedProcess(processId, tracked);
    }

    private string Decorate(string arguments, string slot) =>
        SpoolRoot is null ? arguments : $"{arguments} -uksfTelemetryServer={_serverId} -uksfTelemetrySlot={slot} -uksfTelemetryLaunch={_launchId}";

    private TelemetryLaunchRecord NewRecord(string slot, string unit = null) =>
        new()
        {
            ServerId = _serverId,
            LaunchId = _launchId,
            Slot = slot,
            Unit = unit,
            SpoolRoot = SpoolRoot
        };

    private void Record(string slot, int processId, TrackedProcess tracked)
    {
        if (SpoolRoot is null) return;
        try
        {
            if (tracked is null) throw new InvalidOperationException($"process {processId} could not be identified");
            var record = NewRecord(slot);
            record.ProcessId = tracked.ProcessId;
            record.StartedAt = tracked.StartedAt;
            record.BootId = tracked.BootId;
            record.StartTicks = tracked.StartTicks;
            _service.Launches.Save(record);
        }
        catch (Exception exception)
        {
            _service.Logger?.LogError($"Telemetry launch record failed for {_serverId} slot {slot}", exception);
        }
    }
}
