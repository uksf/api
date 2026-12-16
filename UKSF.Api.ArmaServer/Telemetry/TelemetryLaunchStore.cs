using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry;

[JsonConverter(typeof(JsonStringEnumConverter<TelemetryLaunchState>))]
public enum TelemetryLaunchState
{
    Intent,
    Started
}

public sealed partial class TelemetryLaunchRecord
{
    [GeneratedRegex("^uksf-arma@[A-Za-z0-9_-]+\\.service$")]
    private static partial Regex UnitName();

    public string Id { get; set; }
    public string LaunchId { get; set; }
    public string ServerId { get; set; }
    public string Slot { get; set; }
    public string Unit { get; set; }
    public TelemetryLaunchState State { get; set; }
    public string Instance { get; set; }
    public int ProcessId { get; set; }
    public DateTime StartedAt { get; set; }
    public string BootId { get; set; }
    public long? StartTicks { get; set; }
    public string SpoolRoot { get; set; }
    public bool Ingested { get; set; }
    public HashSet<string> Committed { get; set; } = [];
    public DateTime? ExitSeenAt { get; set; }

    [JsonIgnore]
    public TrackedProcess Identity => new(ProcessId, StartedAt, BootId, StartTicks);

    [JsonIgnore]
    public string Folder => Path.Combine(SpoolRoot, ServerId, Slot, LaunchId);

    internal bool Complete =>
        TelemetryLaunchStore.FileId(Id) &&
        TelemetryLaunchStore.Component(ServerId) &&
        TelemetryLaunchStore.Component(Slot) &&
        TelemetryLaunchStore.Component(LaunchId) &&
        (Unit is null ? ProcessId > 0 && StartedAt != default : UnitName().IsMatch(Unit)) &&
        !string.IsNullOrEmpty(SpoolRoot) &&
        Path.IsPathFullyQualified(SpoolRoot);
}

public sealed record TelemetryPending(IReadOnlyList<TelemetryLaunchRecord> Items, IReadOnlyList<string> Roots, string Error, string Unreadable = null);

public sealed class TelemetryLaunchStore(string stateRoot)
{
    public string Root { get; } = Path.GetFullPath(stateRoot);

    public void Save(TelemetryLaunchRecord record)
    {
        if (!FileId(record.Id)) record.Id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Root);
        var path = PathOf(record);
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, record);
            file.Flush(true);
        }

        File.Move(temp, path, true);
        TelemetryDiskSync.SyncDirectories(Root);
    }

    public void Remove(TelemetryLaunchRecord record)
    {
        File.Delete(PathOf(record));
        TelemetryDiskSync.SyncDirectories(Root);
    }

    public TelemetryPending Read(CancellationToken cancellationToken = default)
    {
        var items = new List<TelemetryLaunchRecord>();
        var roots = new List<string>();
        string error = null;
        string unreadable = null;
        try
        {
            foreach (var path in Directory.EnumerateFiles(Root, "*.json").Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = ReadOne(path, out var readable);
                if (!readable) unreadable ??= path;
                var root = SpoolOf(record);
                if (root is not null) roots.Add(root);
                if (root is not null && record.Complete && Path.GetFileName(path) == record.Id + ".json") items.Add(record);
                else error ??= path;
            }
        }
        catch (DirectoryNotFoundException)
        {
            return new TelemetryPending([], [], null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error ??= Root;
            unreadable ??= Root;
        }

        return new TelemetryPending(items, roots.Distinct().ToList(), error, unreadable);
    }

    private static TelemetryLaunchRecord ReadOne(string path, out bool readable)
    {
        readable = true;
        try
        {
            return JsonSerializer.Deserialize<TelemetryLaunchRecord>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            readable = false;
            return null;
        }
    }

    private static string SpoolOf(TelemetryLaunchRecord record)
    {
        try
        {
            return record is not null && Path.IsPathFullyQualified(record.SpoolRoot ?? "") ? Path.GetFullPath(record.SpoolRoot) : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private string PathOf(TelemetryLaunchRecord record) => Path.Combine(Root, record.Id + ".json");

    internal static bool FileId(string value) => value is { Length: > 0 and <= 64 } && value.All(char.IsAsciiLetterOrDigit);

    internal static bool Component(string value) =>
        value is { Length: > 0 and <= 128 } && value is not ("." or "..") && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
