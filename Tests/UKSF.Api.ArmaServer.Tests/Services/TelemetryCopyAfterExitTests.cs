using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyAfterExitTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly AsyncLocal<Host> Ambient = new();
    private static readonly DateTime Started = new(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc);
    private readonly Host _host;

    public TelemetryCopyAfterExitTests() : base(Host.Create())
    {
        _host = Ambient.Value;
        _mockContext.Setup(x => x.Replace(It.IsAny<DomainGameServer>())).Returns(Task.CompletedTask);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
    }

    [Fact]
    public async Task Kill_LeavesTheRecordEligible_AndALaterGonePassCopiesIt() => await StopThenCopy(server => _sut.KillServerAsync(server));

    [Fact]
    public async Task Stop_LeavesTheRecordEligible_AndALaterGonePassCopiesIt() =>
        await StopThenCopy(server =>
            {
                server.Status.Running = true;
                return _sut.StopServerAsync(server);
            }
        );

    [Fact]
    public async Task BulkKill_LeavesTheRecordEligible_AndALaterGonePassCopiesIt() => await StopThenCopy(_ => _sut.KillAllAsync());

    [Fact]
    public async Task HeadlessPrune_LeavesTheRecordEligible_AndALaterGonePassCopiesIt()
    {
        var body = Body("prune");
        var record = Place("launch1", "hc-0", 4242, "boot-a", 10, body);
        var server = TrackedServer();
        server.HeadlessClients = [new TrackedProcess(4242, Started, "boot-a", 10)];
        _servers.Add(server);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        try
        {
            await _sut.PruneDeadHeadlessClients(server);
            Reload(record).Copied.Should().BeFalse();
            Stored(body).Should().BeFalse();
            server.HeadlessClients.Should().BeEmpty();

            await _sut.CopyExitedLaunchesAsync();
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = null;
        }

        Reload(record).Copied.Should().BeTrue();
        ReadStored(body).Should().Be(body);
    }

    [Fact]
    public async Task UnknownThenGone_CopiesOnce()
    {
        var body = Body("once");
        var record = Place("launch1", "dedi", 4242, "boot-a", 10, body);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);
        try
        {
            await _sut.CopyExitedLaunchesAsync();
            Reload(record).Copied.Should().BeFalse();
            Stored(body).Should().BeFalse();

            OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
            await _sut.CopyExitedLaunchesAsync();
            await _sut.CopyExitedLaunchesAsync();
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = null;
        }

        Reload(record).Copied.Should().BeTrue();
        ReadStored(body).Should().Be(body);
        Directory.GetFiles(_host.Store).Should().ContainSingle();
    }

    [Fact]
    public async Task SharedPid_CopiesOnlyTheProvenRecord()
    {
        var proven = Body("proven");
        var live = Body("live");
        var gone = Place("old-launch", "dedi", 50, "boot-a", 200, proven);
        var running = Place("new-launch", "dedi", 50, "boot-a", 100, live);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, Started, "boot-a", 100);
        try
        {
            await _sut.CopyExitedLaunchesAsync();
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = null;
        }

        Reload(gone).Copied.Should().BeTrue();
        Reload(running).Copied.Should().BeFalse();
        ReadStored(proven).Should().Be(proven);
        Stored(live).Should().BeFalse();
        File.ReadAllText(Segment("new-launch", "dedi")).Should().Be(live);
    }

    private async Task StopThenCopy(Func<DomainGameServer, Task> act)
    {
        var body = Body("kept");
        var record = Place("launch1", "dedi", 4242, "boot-a", 10, body);
        var server = TrackedServer();
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns((System.Diagnostics.Process)null);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);

        await act(server);

        Reload(record).Copied.Should().BeFalse();
        Stored(body).Should().BeFalse();
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        try
        {
            await _sut.CopyExitedLaunchesAsync();
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = null;
        }

        Reload(record).Copied.Should().BeTrue();
        ReadStored(body).Should().Be(body);
    }

    private TelemetryLaunchRecord Place(string launch, string slot, int pid, string boot, long ticks, string body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Segment(launch, slot))!);
        File.WriteAllText(Segment(launch, slot), body);
        var record = new TelemetryLaunchRecord
        {
            ServerId = "s1",
            Slot = slot,
            LaunchId = launch,
            ProcessId = pid,
            StartedAt = Started,
            BootId = boot,
            StartTicks = ticks,
            SpoolRoot = _host.Spool
        };
        _host.Service.Launches.Save(record);
        return record;
    }

    private string Segment(string launch, string slot) => Path.Combine(_host.Spool, "v3", "s1", slot, launch, "run-1", "7", "seg.open");
    private TelemetryLaunchRecord Reload(TelemetryLaunchRecord record) => _host.Service.Launches.All().Should().Contain(item => item.Id == record.Id).Which;
    private bool Stored(string body) => File.Exists(Path.Combine(_host.Store, Hash(body)));
    private string ReadStored(string body) => File.ReadAllText(Path.Combine(_host.Store, Hash(body)));
    private static string Body(string row) => $"H\trun-1\t7\tdedi\t4\t1710000000000\t0\t0\nS\t{row}\n";
    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private static DomainGameServer TrackedServer() =>
        new()
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 4242,
            HeadlessClients = [],
            Status = new GameServerStatus()
        };

    public void Dispose()
    {
        OwnedProcesses.SightingReader.Value = null;
        foreach (var path in new[] { _host.Store, _host.Spool, _host.State })
            if (Directory.Exists(path))
                Directory.Delete(path, true);
    }

    private sealed class Host
    {
        public string Store { get; init; }
        public string Spool { get; init; }
        public string State { get; init; }
        public TelemetryService Service { get; set; }

        public static TelemetryService Create()
        {
            var id = Guid.NewGuid().ToString("N");
            var host = new Host
            {
                Store = Path.Combine(Path.GetTempPath(), "telemetry-exit-store-" + id),
                Spool = Path.Combine(Path.GetTempPath(), "telemetry-exit-spool-" + id),
                State = Path.Combine(Path.GetTempPath(), "telemetry-exit-state-" + id)
            };
            host.Service = new TelemetryService(
                new TelemetryMemoryIndex(),
                new ConfigurationBuilder().AddInMemoryCollection(
                                              new Dictionary<string, string>
                                              {
                                                  ["Telemetry:StorageRoot"] = host.Store,
                                                  ["Telemetry:StateRoot"] = host.State,
                                                  ["Telemetry:SpoolRoot"] = host.Spool
                                              }
                                          )
                                          .Build(),
                TelemetryFixSupport.CopyClock
            );
            Ambient.Value = host;
            return host.Service;
        }
    }
}
