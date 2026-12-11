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

public static class TelemetryLaunchStore
{
    public static string StateRoot { get; set; } = Path.Combine(AppContext.BaseDirectory, "telemetry-state");

    public static void Save(TelemetryLaunchRecord record)
    {
        Directory.CreateDirectory(StateRoot);
        var path = Path.Combine(StateRoot, $"{record.LaunchId}.json");
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, record);
            file.Flush(true);
        }

        File.Move(temp, path, true);
        TelemetryDiskSync.SyncDirectories(StateRoot);
    }

    public static IReadOnlyList<TelemetryLaunchRecord> All() =>
        !Directory.Exists(StateRoot)
            ? []
            : Directory.GetFiles(StateRoot, "*.json")
                       .Select(path => JsonSerializer.Deserialize<TelemetryLaunchRecord>(File.ReadAllText(path)))
                       .Where(record => record is not null)
                       .ToList();
}

public sealed class TelemetryLaunchSession
{
    private readonly TelemetryLaunchRecord _record;

    private TelemetryLaunchSession(TelemetryLaunchRecord record) => _record = record;

    public static TelemetryLaunchSession Begin(string serverId, string executable, int headlessClients, TelemetryService service)
    {
        if (!Safe(serverId)) throw new InvalidOperationException("Invalid telemetry server identity");
        var exeDir = Path.GetFullPath(Path.GetDirectoryName(executable) ?? ".");
        service.ValidateSpool(Path.Combine(exeDir, "uksf_telemetry"));
        var record = new TelemetryLaunchRecord
        {
            ServerId = serverId,
            LaunchId = Guid.NewGuid().ToString("N"),
            ExeDirectory = exeDir
        };
        foreach (var slot in new[] { "dedi" }.Concat(Enumerable.Range(0, headlessClients).Select(index => $"hc-{index}")))
            record.Slots.Add(new TelemetrySlotRecord { Slot = slot, Folder = Path.Combine(exeDir, "uksf_telemetry", "v3", serverId, slot, record.LaunchId) });
        TelemetryLaunchStore.Save(record);
        return new TelemetryLaunchSession(record);
    }

    public string Decorate(string arguments, string slot) =>
        $"{arguments} -uksfTelemetryServer={_record.ServerId} -uksfTelemetrySlot={slot} -uksfTelemetryLaunch={_record.LaunchId}";

    public void Note(string slot, int pid, DateTime? startedAt)
    {
        var entry = _record.Slots.Single(item => item.Slot == slot);
        entry.ProcessId = pid > 0 ? pid : null;
        entry.StartedAt = startedAt;
        TelemetryLaunchStore.Save(_record);
    }

    private static bool Safe(string value) => value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
