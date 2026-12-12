using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryRound4LaunchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-r4-launch", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();

    [Fact]
    public void SyntheticLaunch_RecordsTheProducerFolderDespiteStaleIdentity()
    {
        var previous = SaveIdentity();
        var relative = "rel-spool-" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", relative);
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_SERVER", "stale-server");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_SLOT", "hc-9");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_LAUNCH", "stale-launch");
        var profiles = Path.Combine(_root, "profiles");
        var configs = Path.Combine(_root, "configs");
        var missions = Path.Combine(_root, "missions");
        var exe = Path.Combine(_root, "arma3server_x64.exe");
        var mod = Path.Combine(_root, "@mod");
        Directory.CreateDirectory(profiles);
        Directory.CreateDirectory(configs);
        Directory.CreateDirectory(missions);
        Directory.CreateDirectory(mod);
        File.WriteAllText(exe, "stub");
        var captured = new List<string>();
        var utilities = new Mock<IProcessUtilities>();
        utilities.Setup(x => x.LaunchManagedProcess(
                            It.IsAny<string>(),
                            It.IsAny<string>(),
                            ProcessPriorityClass.Normal,
                            It.IsAny<IReadOnlyDictionary<string, string>>()
                        )
                 )
                 .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, args, _, _) => captured.Add(args))
                 .Returns(42);
        try
        {
            var result = new SyntheticServerLauncher(utilities.Object, profiles, configs, missions).Launch(Spec(exe, mod));
            captured.Should().ContainSingle();
            var serverArgs = captured[0];
            serverArgs.Should().Contain("-uksfTelemetryServer=SynthProbe");
            serverArgs.Should().Contain("-uksfTelemetrySlot=dedi");
            serverArgs.Should().NotContain("stale-server").And.NotContain("stale-launch");
            var launch = Flag(serverArgs, "-uksfTelemetryLaunch=");
            var spool = Path.GetFullPath(relative);
            var folder = Path.Combine(spool, "v3", "SynthProbe", "dedi", launch);
            var producer = Path.Combine(folder, "run-1", "1");
            var record = new TelemetryLaunchStore(Path.Combine(profiles, "telemetry-state")).All().Should().ContainSingle().Subject;
            record.Slots.Single(slot => slot.Slot == "dedi").Folder.Should().Be(folder);
            producer.Should().Be(Path.Combine(record.Slots.Single(slot => slot.Slot == "dedi").Folder, "run-1", "1"));
            producer.Should().NotContain("stale");
            var hc = result.PendingHeadlessClients.Should().ContainSingle().Subject;
            Flag(hc.Arguments, "-uksfTelemetryLaunch=").Should().Be(launch);
            Flag(hc.Arguments, "-uksfTelemetrySlot=").Should().Be("hc-0");
            record.Slots.Single(slot => slot.Slot == "hc-0").Folder.Should().Be(Path.Combine(spool, "v3", "SynthProbe", "hc-0", launch));
            DevRunProcess.Launch(utilities.Object, hc.Executable, hc.Arguments);
            captured.Should().HaveCount(2);
            captured[1].Should().Be(hc.Arguments);
        }
        finally
        {
            Restore(previous);
        }
    }

    [LinuxFact]
    public void SetsidChildReceivesTheRecordedSpool() => Probe(TelemetryLinuxProbe.Setsid);

    [LinuxFact]
    public void UnitChildReceivesTheRecordedSpool() => Probe(TelemetryLinuxProbe.Unit);

    private void Probe(Func<string, IReadOnlyDictionary<string, string>, string> child)
    {
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        var relative = "rel-spool-" + Guid.NewGuid().ToString("N");
        var childDir = Path.Combine(_root, "child");
        Directory.CreateDirectory(childDir);
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", relative);
        try
        {
            var session = TelemetryLaunchSession.Begin("server", Path.Combine(childDir, "arma.exe"), 0, new TelemetryService(_index, Config()));
            child(childDir, session.Environment).Should().Be(Path.GetFullPath(relative));
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    private IConfiguration Config() =>
        new ConfigurationBuilder().AddInMemoryCollection(
                                      new Dictionary<string, string> { ["Telemetry:StorageRoot"] = _root, ["Telemetry:StateRoot"] = _root + "-state" }
                                  )
                                  .Build();

    private static Dictionary<string, string> SaveIdentity() =>
        new()
        {
            ["UKSF_TELEMETRY_DIR"] = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR"),
            ["UKSF_TELEMETRY_SERVER"] = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_SERVER"),
            ["UKSF_TELEMETRY_SLOT"] = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_SLOT"),
            ["UKSF_TELEMETRY_LAUNCH"] = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_LAUNCH")
        };

    private static void Restore(Dictionary<string, string> previous)
    {
        foreach (var pair in previous) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
    }

    private static SyntheticLaunchSpec Spec(string exe, string mod) =>
        new(
            "SynthProbe",
            "SynthProbe.cfg",
            "SynthProbe.VR",
            exe,
            3304,
            3305,
            [mod],
            "hostname=\"x\";",
            "version=54;",
            "respawn=\"INSTANT\";",
            new Dictionary<string, string> { ["fn_user.sqf"] = "diag_log \"hi\";" },
            HeadlessClients: 1
        );

    private static string Flag(string args, string name) => args.Split(' ').Single(part => part.StartsWith(name, StringComparison.Ordinal))[name.Length..];

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }
}
