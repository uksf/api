using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public class TelemetryExitStartupTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly string State = Path.Combine(Path.GetTempPath(), "uksf-exit-state-" + Guid.NewGuid().ToString("N"));
    private static readonly string Store = Path.Combine(Path.GetTempPath(), "uksf-exit-store-" + Guid.NewGuid().ToString("N"));
    private static readonly string Spool = Path.Combine(Path.GetTempPath(), "uksf-exit-spool-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Started = new(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc);

    public TelemetryExitStartupTests() : base(Service()) { }

    private static TelemetryService Service() =>
        new(
            new TelemetryMemoryIndex(),
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string> { ["Telemetry:StateRoot"] = State, ["Telemetry:StorageRoot"] = Store }
                                      )
                                      .Build()
        );

    [Fact]
    public async Task Startup_CopiesAGoneLaunchAndSkipsUnknown()
    {
        var body = "H\trun-1\t7\tdedi\t9\t1710000000000\t0\t0\nS\trow\n";
        var gone = Path.Combine(Spool, "gone");
        var unknown = Path.Combine(Spool, "unknown");
        Directory.CreateDirectory(gone);
        Directory.CreateDirectory(unknown);
        File.WriteAllText(Path.Combine(gone, "seg.open"), body);
        File.WriteAllText(Path.Combine(unknown, "seg.open"), body.Replace("\t9\t", "\t8\t", StringComparison.Ordinal));
        new TelemetryLaunchStore(State).Save(
            new TelemetryLaunchRecord
            {
                LaunchId = "abc",
                ServerId = "s1",
                Slots =
                [
                    new TelemetrySlotRecord
                    {
                        Slot = "dedi",
                        Folder = gone,
                        ProcessId = 4242,
                        StartedAt = Started
                    },
                    new TelemetrySlotRecord
                    {
                        Slot = "hc-0",
                        Folder = unknown,
                        ProcessId = 4243,
                        StartedAt = Started
                    }
                ]
            }
        );
        OwnedProcesses.SightingReader.Value = pid => pid == 4242 ? new ProcessSighting(ProcessSight.Absent) : new ProcessSighting(ProcessSight.Unreadable);
        try
        {
            await _sut.CopyExitedLaunchesAsync();
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = null;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        File.ReadAllText(Path.Combine(Store, hash)).Should().Be(body);
        Directory.GetFiles(Store).Should().ContainSingle();
    }

    public void Dispose()
    {
        OwnedProcesses.SightingReader.Value = null;
        foreach (var path in new[] { State, Store, Spool })
            if (Directory.Exists(path))
                Directory.Delete(path, true);
    }
}
