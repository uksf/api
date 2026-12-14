using System.Security.Cryptography;
using System.Text;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed partial class TelemetryService
{
    private const int TokenLifetimeDays = 31;
    private readonly IConfiguration _configuration;
    private readonly ITelemetryIndex _index;
    private readonly string _root;
    private readonly HashSet<string> _spools = [];

    public TelemetryService(ITelemetryIndex index, IConfiguration configuration, TimeProvider clock = null, IUksfLogger logger = null)
    {
        _index = index;
        Clock = clock ?? TimeProvider.System;
        Logger = logger;
        _configuration = configuration;
        _root = Path.GetFullPath(configuration["Telemetry:StorageRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry"));
        Launches = new TelemetryLaunchStore(configuration["Telemetry:StateRoot"] ?? Path.Combine(AppContext.BaseDirectory, "telemetry-state"));
    }

    public TelemetryLaunchStore Launches { get; }
    internal TimeProvider Clock { get; }
    internal IUksfLogger Logger { get; }
    internal TelemetryDailyGate Diagnostics { get; } = new();
    internal Lock RootLock { get; } = new();
    internal string Archive => _root;

    public TelemetryLaunch Begin(string serverId, string executable)
    {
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
            if (TelemetryPaths.Overlap(_root, full)) throw new InvalidOperationException("Telemetry archive overlaps the spool root " + full);
            if (TelemetryPaths.Overlap(Launches.Root, full)) throw new InvalidOperationException("Telemetry state overlaps the spool root " + full);
            _spools.Add(full);
        }
    }

    internal IReadOnlyList<string> AdmittedSpools() => [.. _spools];

    public void AdmitConfiguredRoots(IEnumerable<string> serverRoots)
    {
        if (TelemetryPaths.Overlap(_root, Launches.Root)) throw new InvalidOperationException("Telemetry archive overlaps the telemetry state root");
        if (TelemetryRoot.Chosen(_configuration) is { } chosen) Admit(chosen);
        foreach (var serverRoot in serverRoots ?? [])
        {
            if (string.IsNullOrWhiteSpace(serverRoot)) continue;
            Admit(TelemetryRoot.Resolve(_configuration, ArmaServerExecutable.PathIn(serverRoot.Trim())));
        }
    }

    public void DeleteAbandonedTemps()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var path in Directory.EnumerateFiles(_root))
            if (TelemetryPaths.IsStoreTemp(Path.GetFileName(path)))
                File.Delete(path);
    }

    public async Task<string> IssueToken(string runId, int producerId)
    {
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
