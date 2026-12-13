using System.Text.Json;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetrySlotRecord
{
    public string Slot { get; set; }
    public string Folder { get; set; }
    public int? ProcessId { get; set; }
    public DateTime? StartedAt { get; set; }
}

public sealed class TelemetryLaunchRecord
{
    public string LaunchId { get; set; }
    public string ServerId { get; set; }
    public string ExeDirectory { get; set; }
    public List<TelemetrySlotRecord> Slots { get; set; } = [];
}

public sealed class TelemetryLaunchStore(string stateRoot)
{
    public void Save(TelemetryLaunchRecord record)
    {
        Directory.CreateDirectory(stateRoot);
        var path = Path.Combine(stateRoot, $"{record.LaunchId}.json");
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, record);
            file.Flush(true);
        }

        File.Move(temp, path, true);
        TelemetryDiskSync.SyncDirectories(stateRoot);
    }

    public IReadOnlyList<TelemetryLaunchRecord> All() =>
        !Directory.Exists(stateRoot)
            ? []
            : Directory.GetFiles(stateRoot, "*.json")
                       .Select(path => JsonSerializer.Deserialize<TelemetryLaunchRecord>(File.ReadAllText(path)))
                       .Where(record => record is not null)
                       .ToList();
}

public sealed class TelemetryLaunchSession
{
    private readonly TelemetryLaunchRecord _record;
    private readonly TelemetryLaunchStore _store;

    private TelemetryLaunchSession(TelemetryLaunchRecord record, TelemetryLaunchStore store, string spoolRoot)
    {
        _record = record;
        _store = store;
        SpoolRoot = spoolRoot;
    }

    public static TelemetryLaunchSession Begin(string serverId, string executable, int headlessClients, TelemetryService service) =>
        Open(serverId, executable, headlessClients, service.Launches, service.ValidateSpool);

    internal static TelemetryLaunchSession Open(
        string serverId,
        string executable,
        int headlessClients,
        TelemetryLaunchStore store,
        Action<string> validateSpool
    )
    {
        if (!Safe(serverId)) throw new InvalidOperationException("Invalid telemetry server identity");
        var directory = Path.GetDirectoryName(executable);
        var exeDir = Path.GetFullPath(string.IsNullOrEmpty(directory) ? "." : directory);
        var spool = TelemetryPaths.SpoolRoot(executable);
        validateSpool?.Invoke(spool);
        var record = new TelemetryLaunchRecord
        {
            ServerId = serverId,
            LaunchId = Guid.NewGuid().ToString("N"),
            ExeDirectory = exeDir
        };
        foreach (var slot in new[] { "dedi" }.Concat(Enumerable.Range(0, headlessClients).Select(index => $"hc-{index}")))
            record.Slots.Add(new TelemetrySlotRecord { Slot = slot, Folder = Path.Combine(spool, "v3", serverId, slot, record.LaunchId) });
        store.Save(record);
        return new TelemetryLaunchSession(record, store, spool);
    }

    public string SpoolRoot { get; }

    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string> { ["UKSF_TELEMETRY_DIR"] = SpoolRoot };

    public static IReadOnlyDictionary<string, string> EnvironmentFor(string executable) =>
        new Dictionary<string, string> { ["UKSF_TELEMETRY_DIR"] = TelemetryPaths.SpoolRoot(executable) };

    public string Folder(string slot) => _record.Slots.FirstOrDefault(item => item.Slot == slot)?.Folder;

    public string FolderForProcess(int processId) => _record.Slots.FirstOrDefault(item => item.ProcessId == processId)?.Folder;

    public string Decorate(string arguments, string slot) =>
        $"{arguments} -uksfTelemetryServer={_record.ServerId} -uksfTelemetrySlot={slot} -uksfTelemetryLaunch={_record.LaunchId}";

    public void Note(string slot, int pid, DateTime? startedAt)
    {
        var entry = _record.Slots.Single(item => item.Slot == slot);
        entry.ProcessId = pid > 0 ? pid : null;
        entry.StartedAt = startedAt;
        _store.Save(_record);
    }

    private static bool Safe(string value) => value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
