using System.Text.Json;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryLaunchRecord
{
    public string Id { get; set; }
    public string LaunchId { get; set; }
    public string ServerId { get; set; }
    public string Slot { get; set; }
    public int ProcessId { get; set; }
    public DateTime StartedAt { get; set; }
    public string BootId { get; set; }
    public long? StartTicks { get; set; }
    public string SpoolRoot { get; set; }
    public string Executable { get; set; }
    public bool Ingested { get; set; }
    public bool Copied { get; set; }

    public TrackedProcess Identity => new(ProcessId, StartedAt, BootId, StartTicks);
}

public sealed class TelemetryLaunchStore(string stateRoot)
{
    public void Save(TelemetryLaunchRecord record)
    {
        if (string.IsNullOrEmpty(record.Id) || !FileId(record.Id)) record.Id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stateRoot);
        var path = Path.Combine(stateRoot, record.Id + ".json");
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, record);
            file.Flush(true);
        }

        File.Move(temp, path, true);
        TelemetryDiskSync.SyncDirectories(stateRoot);
    }

    public bool HasPending()
    {
        var listing = Read();
        if (listing.Unusable is not null) return true;
        foreach (var record in listing.Records)
            if (!record.Copied)
                return true;
        return false;
    }

    public IReadOnlyList<TelemetryLaunchRecord> All() => Read().Records;

    public IReadOnlyList<TelemetryLaunchRecord> AllOrNull()
    {
        var listing = Read();
        return listing.Unusable is null ? listing.Records : null;
    }

    public string FirstUnusable() => Read().Unusable;

    private (List<TelemetryLaunchRecord> Records, string Unusable) Read()
    {
        try
        {
            if (!Listable(out var missing)) return missing ? ([], null) : ([], stateRoot);
            var records = new List<TelemetryLaunchRecord>();
            string unusable = null;
            foreach (var path in Directory.GetFiles(stateRoot, "*.json"))
            {
                try
                {
                    var record = JsonSerializer.Deserialize<TelemetryLaunchRecord>(File.ReadAllText(path));
                    if (record is null) unusable ??= path;
                    else records.Add(record);
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                {
                    unusable ??= path;
                }
            }

            return (records, unusable);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ([], stateRoot);
        }
    }

    private bool Listable(out bool missing)
    {
        missing = false;
        try
        {
            if (Directory.Exists(stateRoot)) return true;
            _ = new DirectoryInfo(stateRoot).EnumerateFileSystemInfos().FirstOrDefault();
            return true;
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            missing = true;
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool FileId(string value) => value.Length is > 0 and <= 64 && value.All(char.IsAsciiLetterOrDigit);
}

public sealed class TelemetryLaunchSession
{
    private readonly string _executable;
    private readonly string _launchId;
    private readonly string _serverId;
    private readonly TelemetryLaunchStore _store;

    private TelemetryLaunchSession(string serverId, string launchId, TelemetryLaunchStore store, string spoolRoot, string executable)
    {
        _serverId = serverId;
        _launchId = launchId;
        _store = store;
        _executable = executable;
        SpoolRoot = spoolRoot;
    }

    public string LaunchId => _launchId;
    public string SpoolRoot { get; }

    public static TelemetryLaunchSession Begin(string serverId, string executable, TelemetryService service)
    {
        var spool = service.ResolveSpool(executable);
        return Open(serverId, executable, service.Launches, service.ValidateSpool, spool);
    }

    internal static TelemetryLaunchSession Open(string serverId, string executable, TelemetryLaunchStore store, Action<string> validateSpool, string spool)
    {
        if (!Safe(serverId)) throw new InvalidOperationException("Invalid telemetry server identity");
        validateSpool?.Invoke(spool);
        return new TelemetryLaunchSession(serverId, Guid.NewGuid().ToString("N"), store, spool, executable);
    }

    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string> { ["UKSF_TELEMETRY_DIR"] = SpoolRoot };

    public static IReadOnlyDictionary<string, string> EnvironmentFor(string executable) =>
        new Dictionary<string, string> { ["UKSF_TELEMETRY_DIR"] = TelemetryRoot.Resolve(null, executable) };

    public string Folder(string slot) => Path.Combine(SpoolRoot, _serverId, slot, _launchId);

    public string Decorate(string arguments, string slot) =>
        $"{arguments} -uksfTelemetryServer={_serverId} -uksfTelemetrySlot={slot} -uksfTelemetryLaunch={_launchId}";

    public void Note(string slot, TrackedProcess tracked)
    {
        if (tracked is null || tracked.ProcessId <= 0) return;
        if (!Safe(slot)) throw new InvalidOperationException("Invalid telemetry slot");
        _store.Save(
            new TelemetryLaunchRecord
            {
                ServerId = _serverId,
                LaunchId = _launchId,
                Slot = slot,
                ProcessId = tracked.ProcessId,
                StartedAt = tracked.StartedAt,
                BootId = tracked.BootId,
                StartTicks = tracked.StartTicks,
                SpoolRoot = SpoolRoot,
                Executable = _executable
            }
        );
    }

    private static bool Safe(string value) => value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
