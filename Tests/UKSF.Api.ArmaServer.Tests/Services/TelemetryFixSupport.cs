using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Tests.Services;

internal sealed class TelemetryFixParts
{
    public Mock<IGameServersContext> Context { get; init; }
    public List<DomainGameServer> Servers { get; init; }
    public Mock<IGameServerHelpers> Helpers { get; init; }
    public Mock<IProcessUtilities> Process { get; init; }
    public Mock<IHttpClientFactory> Http { get; init; }
    public Mock<IHubContext<ServersHub, IServersClient>> Hub { get; init; }
    public Mock<IMissionsService> Missions { get; init; }
    public Mock<IRptLogService> Rpt { get; init; }
    public Mock<IMissionStatsService> Stats { get; init; }
    public Mock<IMissionSessionCaptureService> Capture { get; init; }
    public Mock<IVariablesService> Variables { get; init; }
    public Mock<IUksfLogger> Logger { get; init; }
}

internal sealed class TelemetryFixSupport : IDisposable
{
    public static readonly DateTime Started = new(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc);
    internal static TimeProvider CopyClock { get; } = new CopyClockProvider();
    private readonly string _previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
    private readonly TelemetryFixParts _parts;
    public string Home { get; }
    public string Store => Path.Combine(Home, "store");
    public string State => Path.Combine(Home, "state");
    public string Spool { get; }
    public string LastArgs { get; private set; }
    public List<string> Logs { get; } = [];
    public TelemetryService Service { get; }
    public GameServerProcessManager Manager { get; }

    public TelemetryFixSupport(
        TelemetryFixParts parts,
        string configSpool,
        string envSpool,
        ITelemetryIndex index = null,
        string home = null,
        TimeProvider clock = null
    )
    {
        _parts = parts;
        Home = home ?? Path.Combine(Path.GetTempPath(), "telemetry-f3-" + Guid.NewGuid().ToString("N"));
        Spool = configSpool;
        Directory.CreateDirectory(Home);
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", envSpool);
        var values = new Dictionary<string, string> { ["Telemetry:StorageRoot"] = Store, ["Telemetry:StateRoot"] = State };
        if (configSpool is not null) values["Telemetry:SpoolRoot"] = configSpool;
        Service = new TelemetryService(
            index ?? new TelemetryMemoryIndex(),
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            clock ?? CopyClock
        );
        parts.Context.Setup(x => x.Get()).Returns(() => parts.Servers);
        parts.Context.Setup(x => x.Replace(It.IsAny<DomainGameServer>())).Returns(Task.CompletedTask);
        parts.Logger.Setup(x => x.LogWarning(It.IsAny<string>())).Callback<string>(Logs.Add);
        parts.Logger.Setup(x => x.LogInfo(It.IsAny<string>())).Callback<string>(Logs.Add);
        parts.Logger.Setup(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()))
             .Callback<string, Exception>((message, exception) => Logs.Add(message + " " + exception.Message));
        Manager = new GameServerProcessManager(
            parts.Context.Object,
            parts.Helpers.Object,
            parts.Process.Object,
            parts.Http.Object,
            parts.Hub.Object,
            parts.Missions.Object,
            parts.Rpt.Object,
            parts.Stats.Object,
            parts.Capture.Object,
            parts.Variables.Object,
            parts.Logger.Object,
            Service
        );
    }

    public async Task<string> Launch(string serverId, string executable, string body, bool place, Action<string, string> ready = null)
    {
        var server = new DomainGameServer
        {
            Id = serverId,
            Name = serverId,
            NumberHeadlessClients = 0,
            HeadlessClients = [],
            Status = new GameServerStatus()
        };
        _parts.Servers.Add(server);
        var cfg = Path.Combine(Home, serverId + ".cfg");
        _parts.Helpers.Setup(x => x.GetGameServerExecutablePath(server)).Returns(executable);
        _parts.Helpers.Setup(x => x.FormatGameServerLaunchArguments(server)).Returns("-port=2302");
        _parts.Helpers.Setup(x => x.GetGameServerConfigPath(server)).Returns(cfg);
        _parts.Helpers.Setup(x => x.FormatGameServerConfig(server, 10, "mission.Altis.pbo")).Returns("config");
        string passed = null;
        _parts.Process.Setup(x => x.LaunchManagedProcess(
                                 executable,
                                 It.IsAny<string>(),
                                 ProcessPriorityClass.AboveNormal,
                                 It.IsAny<IReadOnlyDictionary<string, string>>()
                             )
              )
              .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, args, _, env) =>
                  {
                      LastArgs = args;
                      passed = env["UKSF_TELEMETRY_DIR"];
                      if (place) WriteSegment(passed, args, body);
                      ready?.Invoke(passed, args);
                  }
              )
              .Returns(4242);
        _parts.Process.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns(Process.GetCurrentProcess());
        OwnedProcesses.StartTimeReader.Value = _ => Started;
        await Manager.LaunchServerAsync(server, "mission.Altis.pbo", "user", 10);
        return passed;
    }

    public static void WriteSegment(string root, string args, string body)
    {
        var folder = Producer(root, args);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "seg.open"), body);
    }

    public static string Producer(string root, string args) =>
        Path.Combine(root, "v3", Flag(args, "-uksfTelemetryServer="), Flag(args, "-uksfTelemetrySlot="), Flag(args, "-uksfTelemetryLaunch="), "run-1", "7");

    public static string LaunchFolder(string root, string args) =>
        Path.Combine(root, "v3", Flag(args, "-uksfTelemetryServer="), Flag(args, "-uksfTelemetrySlot="), Flag(args, "-uksfTelemetryLaunch="));

    public static string Flag(string args, string name)
    {
        var value = args[(args.IndexOf(name, StringComparison.Ordinal) + name.Length)..];
        var end = value.IndexOf(' ');
        return end < 0 ? value : value[..end];
    }

    public static string Body(string row) => $"H\trun-1\t7\tdedi\t4\t1710000000000\t0\t0\nS\t{row}\n";
    public static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
    public bool Archived(string body) => File.Exists(Path.Combine(Store, Hash(body)));
    public string ReadArchive(string body) => File.ReadAllText(Path.Combine(Store, Hash(body)));

    public bool RecordContains(string text)
    {
        var escaped = text.Replace("\\", "\\\\");
        return Directory.Exists(State) && Directory.GetFiles(State, "*.json").Any(path => File.ReadAllText(path).Contains(escaped, StringComparison.Ordinal));
    }

    private sealed class CopyClockProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Started.AddDays(1), TimeSpan.Zero);
    }

    public void Dispose()
    {
        OwnedProcesses.SightingReader.Value = null;
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", _previous);
        if (!Directory.Exists(Home)) return;
        foreach (var path in Directory.EnumerateFileSystemEntries(Home, "*", SearchOption.AllDirectories))
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

        try
        {
            if (Directory.Exists(Store)) Directory.Delete(Store, false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

        try
        {
            Directory.Delete(Home, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}
