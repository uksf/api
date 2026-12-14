using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class TelemetrySpool : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "telemetry-spool-tests", Guid.NewGuid().ToString("N"));

    private readonly string _configuredSpool;

    public TelemetrySpool(string configuredSpool = null, ITelemetryIndex index = null)
    {
        Spool = Path.Combine(_home, "spool");
        Directory.CreateDirectory(Spool);
        Index = index ?? new TelemetryMemoryIndex();
        Logger.Setup(x => x.LogWarning(It.IsAny<string>())).Callback<string>(Warnings.Add);
        _configuredSpool = configuredSpool ?? Spool;
        Service = Restarted();
        Service.Start([]);
    }

    public TelemetryService Restarted() =>
        new(
            Index,
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string>
                                          {
                                              ["Telemetry:StorageRoot"] = Archive,
                                              ["Telemetry:StateRoot"] = State,
                                              ["Telemetry:SpoolRoot"] = _configuredSpool
                                          }
                                      )
                                      .Build(),
            Clock,
            Logger.Object
        );

    public string Archive => Path.Combine(_home, "archive");
    public string State => Path.Combine(_home, "state");
    public string Spool { get; }
    public string Home => _home;
    public ITelemetryIndex Index { get; }
    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
    public Mock<IUksfLogger> Logger { get; } = new();
    public List<string> Warnings { get; } = [];
    public TelemetryService Service { get; }

    public TelemetryLaunchRecord Launch(TrackedProcess identity, string spool = null)
    {
        var record = new TelemetryLaunchRecord
        {
            ServerId = "srv",
            LaunchId = Guid.NewGuid().ToString("N"),
            Slot = "dedi",
            ProcessId = identity.ProcessId,
            StartedAt = identity.StartedAt,
            BootId = identity.BootId,
            StartTicks = identity.StartTicks,
            SpoolRoot = Path.GetFullPath(spool ?? Spool)
        };
        AdmitLikeALaunch(record.SpoolRoot);
        Service.Launches.Save(record);
        Directory.CreateDirectory(record.Folder);
        return record;
    }

    private void AdmitLikeALaunch(string spool)
    {
        try
        {
            Service.Admit(spool);
        }
        catch (InvalidOperationException) { }
    }

    public string Write(TelemetryLaunchRecord record, string run, int producer, string fileName, byte[] bytes)
    {
        var directory = Path.Combine(record.Folder, run, producer.ToString());
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public Task Pass() => TelemetryPendingCopy.Run(Service, CancellationToken.None);

    public string Archived(TelemetryEntry entry) => Path.Combine(Archive, entry.Sha256);

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, true);
    }
}
