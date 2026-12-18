using System.Security.Cryptography;
using System.Text;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed partial class TelemetryService
{
    private const int TokenLifetimeDays = 31;
    private readonly IConfiguration _configuration;
    private readonly ITelemetryIndex _index;
    private readonly HashSet<string> _spools = [];
    private readonly Lazy<TelemetryStores> _stores;
    private volatile bool _admitted;

    public TelemetryService(ITelemetryIndex index, IConfiguration configuration, TimeProvider clock = null, IUksfLogger logger = null)
    {
        _index = index;
        Clock = clock ?? TimeProvider.System;
        Logger = logger;
        _configuration = configuration;
        _stores = new Lazy<TelemetryStores>(ResolveStores);
    }

    public TelemetryLaunchStore Launches => _stores.Value?.Launches;
    internal string Archive => _stores.Value?.Archive;
    internal bool Enabled => _admitted && _stores.Value is not null;
    internal string UploadUrl => _configuration["AppSettings:ApiUrl"] ?? "";
    internal string InstanceId { get; } = Guid.NewGuid().ToString("N");
    internal TimeProvider Clock { get; }
    internal IUksfLogger Logger { get; }
    internal TelemetryDailyGate Diagnostics { get; } = new();
    internal Lock RootLock { get; } = new();
    internal TimeSpan LaunchAttempt { get; set; } = TimeSpan.FromMinutes(2);
    internal LaunchUnits Units { get; set; } = OperatingSystem.IsLinux() ? LaunchUnits.System : null;

    private const string StorageRootKey = "Telemetry:StorageRoot";
    private const string StateRootKey = "Telemetry:StateRoot";

    private TelemetryStores ResolveStores()
    {
        var storageRoot = _configuration[StorageRootKey];
        var stateRoot = _configuration[StateRootKey];
        if (string.IsNullOrWhiteSpace(storageRoot) || string.IsNullOrWhiteSpace(stateRoot))
        {
            Logger?.LogWarning($"Telemetry is off because {StorageRootKey} and {StateRootKey} are not both set");
            return null;
        }

        try
        {
            var archive = Path.GetFullPath(storageRoot);
            var launches = new TelemetryLaunchStore(stateRoot);
            if (TelemetryPaths.Overlap(archive, launches.Root)) throw new InvalidOperationException("Telemetry archive overlaps the telemetry state root");
            return new TelemetryStores(archive, launches);
        }
        catch (Exception exception)
        {
            Logger?.LogError("Telemetry is disabled because its archive or state path is invalid", exception);
            return null;
        }
    }

    internal bool StatisticsEnabled() => _configuration.GetValue<bool>(TelemetryStatisticsMode.Key);

    internal string ArchiveRefusal()
    {
        var storage = _configuration[StorageRootKey];
        var state = _configuration[StateRootKey];
        if (string.IsNullOrWhiteSpace(storage)) return $"{StorageRootKey} is missing";
        if (string.IsNullOrWhiteSpace(state)) return $"{StateRootKey} is missing";
        try
        {
            var archive = Path.GetFullPath(storage);
            var statePath = Path.GetFullPath(state);
            if (TelemetryPaths.Overlap(archive, statePath)) return "Telemetry archive overlaps the telemetry state root";
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    public void Start(IEnumerable<string> serverRoots)
    {
        RefuseRootsInsideTheApplication();
        if (_stores.Value is null) return;
        try
        {
            foreach (var spool in RootInventory(serverRoots)) Admit(spool);
            _admitted = true;
        }
        catch (Exception exception)
        {
            Logger?.LogError("Telemetry is disabled because its spool roots could not be admitted", exception);
        }
    }

    private void RefuseRootsInsideTheApplication()
    {
        foreach (var key in new[] { StorageRootKey, StateRootKey })
        {
            var root = _configuration[key];
            if (!InsideTheApplication(root)) continue;
            var message = $"{key} {root} is inside the application folder {AppContext.BaseDirectory}, which a release replaces; the API will not start";
            Logger?.LogError(message);
            throw new InvalidOperationException(message);
        }
    }

    private static bool InsideTheApplication(string root)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(root) && TelemetryPaths.Within(AppContext.BaseDirectory, Path.GetFullPath(root));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private IEnumerable<string> RootInventory(IEnumerable<string> serverRoots)
    {
        if (TelemetryRoot.Chosen(_configuration) is { } chosen) yield return chosen;
        foreach (var serverRoot in serverRoots ?? [])
        {
            if (!string.IsNullOrWhiteSpace(serverRoot)) yield return TelemetryRoot.Resolve(_configuration, ArmaServerExecutable.PathIn(serverRoot.Trim()));
        }

        var history = Launches.Read();
        if (history.Unreadable is not null) throw new IOException("Telemetry launch state is unreadable at " + history.Unreadable);
        foreach (var recorded in history.Roots) yield return recorded;
    }

    public TelemetryLaunch Begin(string serverId, string executable)
    {
        if (!Enabled) return new TelemetryLaunch(this, serverId, null);
        try
        {
            if (!TelemetryLaunchStore.Component(serverId)) throw new InvalidOperationException("Invalid telemetry server identity");
            var spool = TelemetryRoot.Resolve(_configuration, executable);
            Admit(spool);
            return new TelemetryLaunch(this, serverId, spool);
        }
        catch (Exception exception)
        {
            Logger?.LogError($"Launching {serverId} without telemetry", exception);
            return new TelemetryLaunch(this, serverId, null);
        }
    }

    public void Admit(string spool)
    {
        var full = Path.GetFullPath(spool);
        lock (RootLock)
        {
            if (TelemetryPaths.Overlap(Archive, full)) throw new InvalidOperationException("Telemetry archive overlaps the spool root " + full);
            if (TelemetryPaths.Overlap(Launches.Root, full)) throw new InvalidOperationException("Telemetry state overlaps the spool root " + full);
            _spools.Add(full);
        }
    }

    internal IReadOnlyList<string> AdmittedSpools()
    {
        lock (RootLock) return [.. _spools];
    }

    internal bool Admitted(string spool)
    {
        lock (RootLock) return _spools.Contains(Path.GetFullPath(spool));
    }

    public void DeleteAbandonedTemps()
    {
        if (!Enabled || !Directory.Exists(Archive)) return;
        foreach (var path in Directory.EnumerateFiles(Archive))
            if (TelemetryPaths.IsStoreTemp(Path.GetFileName(path)))
                File.Delete(path);
    }

    public async Task<string> IssueToken(string runId, int producerId)
    {
        if (!Enabled) return null;
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await _index.SaveToken(
            new TelemetryToken
            {
                Hash = HashToken(token),
                RunId = runId,
                ProducerId = producerId,
                ExpiresAt = DateTime.UtcNow.AddDays(TokenLifetimeDays)
            }
        );
        return token;
    }

    public Task<bool> ValidToken(string token, string runId, int producerId) => _index.ValidToken(HashToken(token), runId, producerId, DateTime.UtcNow);

    private static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool ValidIdentity(string runId) => TelemetryLaunchStore.Component(runId);
}

internal sealed record TelemetryStores(string Archive, TelemetryLaunchStore Launches);
