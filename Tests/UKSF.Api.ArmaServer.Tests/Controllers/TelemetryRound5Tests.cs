using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryRound5Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-r5", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();

    private IConfiguration Config(string storage = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(
                                      new Dictionary<string, string>
                                          {
                                              ["Telemetry:StorageRoot"] = storage ?? _root, ["Telemetry:StateRoot"] = _root + "-state"
                                          }
                                  )
                                  .Build();

    [Fact]
    public void DirectorySync_FailsForAPathUnderARegularFile()
    {
        var blocker = Path.Combine(_root, "blocker");
        Directory.CreateDirectory(_root);
        File.WriteAllText(blocker, "x");
        Action act = () => TelemetryDiskSync.SyncDirectories(Path.Combine(blocker, "store"));
        act.Should().Throw<IOException>();
    }

    [Fact]
    public async Task FailedPublicationSync_DoesNotInsert()
    {
        var body = "segment"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        var blocker = Path.Combine(_root, "blocker");
        Directory.CreateDirectory(_root);
        File.WriteAllText(blocker, "x");
        var restore = Arm(_ => TelemetryDiskSync.SyncDirectories(Path.Combine(blocker, "store")));
        try
        {
            var service = new TelemetryService(_index, Config());
            Exception thrown = null;
            try
            {
                await service.Store("run-1", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
            }
            catch (Exception ex)
            {
                thrown = ex;
            }

            (await _index.Get("run-1", 1, 2)).Should().BeNull();
            thrown.Should().BeOfType<IOException>();
            File.Exists(Path.Combine(_root, hash)).Should().BeTrue();
        }
        finally
        {
            restore();
        }
    }

    [Fact]
    public async Task RollbackSync_FollowsRemovalOfANewName()
    {
        var body = "second"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        var seen = new List<bool>();
        var restore = Arm(_ => seen.Add(File.Exists(Path.Combine(_root, hash))));
        try
        {
            var found = new TelemetryEntry
            {
                RunId = "run-1",
                ProducerId = 1,
                SegNo = 2,
                Sha256 = new string('b', 64),
                Bytes = 5
            };
            var service = new TelemetryService(new LateIndex { Found = new TelemetryInsertResult("found", found) }, Config());
            var result = await service.Store("run-1", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
            result.Status.Should().Be("conflict");
            seen.Should().Equal(true, false);
            File.Exists(Path.Combine(_root, hash)).Should().BeFalse();
        }
        finally
        {
            restore();
        }
    }

    [Fact]
    public void TwoDevRunsOnTheSameSlot_ShareTheSlotRootAndKeepDistinctLaunches()
    {
        var serverRoot = Path.Combine(_root, "server");
        var profiles = Path.Combine(_root, "profiles");
        var configs = Path.Combine(_root, "configs");
        var missions = Path.Combine(_root, "missions");
        var mod = Path.Combine(_root, "@mod");
        var spool = Path.Combine(_root, "spool");
        Directory.CreateDirectory(serverRoot);
        Directory.CreateDirectory(profiles);
        Directory.CreateDirectory(configs);
        Directory.CreateDirectory(missions);
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(serverRoot, ArmaServerExecutable.FileName), "stub");
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable("SERVER_PATH_DEV")).Returns(new DomainVariableItem { Key = "SERVER_PATH_DEV", Item = serverRoot });
        variables.Setup(x => x.GetVariable("MODPACK_REPO_PATH"))
                 .Returns(new DomainVariableItem { Key = "MODPACK_REPO_PATH", Item = Path.Combine(_root, "modpack") });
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
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", spool);
        try
        {
            var launcher = new DevRunLauncher(new SyntheticServerLauncher(utilities.Object, profiles, configs, missions), variables.Object);
            const string firstRun = "11111111-1111-1111-1111-111111111111";
            const string secondRun = "22222222-2222-2222-2222-222222222222";
            var first = launcher.Launch(firstRun, "diag_log \"a\";", [mod], headlessClients: 1);
            var second = launcher.Launch(secondRun, "diag_log \"b\";", [mod], headlessClients: 1);
            var records = new TelemetryLaunchStore(Path.Combine(profiles, "telemetry-state")).All();
            records.Should().HaveCount(2);
            var firstRecord = records.Single(record => record.LaunchId == Flag(captured[0], "-uksfTelemetryLaunch="));
            var secondRecord = records.Single(record => record.LaunchId == Flag(captured[1], "-uksfTelemetryLaunch="));
            firstRecord.LaunchId.Should().NotBe(secondRecord.LaunchId);
            var firstSlot = firstRecord.Slots.Single(slot => slot.Slot == "dedi").Folder;
            var secondSlot = secondRecord.Slots.Single(slot => slot.Slot == "hc-0").Folder;
            var secondDedi = secondRecord.Slots.Single(slot => slot.Slot == "dedi").Folder;
            firstSlot.Should().NotBe(secondDedi);
            var segment = Path.Combine(firstSlot, firstRun, "1", "1.open");
            Directory.CreateDirectory(Path.GetDirectoryName(segment)!);
            File.WriteAllText(segment, "H\trun\t1\n");
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            segment.StartsWith(Path.GetDirectoryName(secondDedi) + Path.DirectorySeparatorChar, comparison).Should().BeTrue();
            Path.GetDirectoryName(secondSlot).Should().Be(Path.Combine(Path.GetFullPath(spool), "v3", "dev-3304", "hc-0"));
            Flag(captured[0], "-uksfTelemetryServer=").Should().Be("dev-3304");
            Flag(captured[1], "-uksfTelemetryServer=").Should().Be("dev-3304");
            Flag(first.PendingHeadlessClients.Single().Arguments, "-uksfTelemetryServer=").Should().Be("dev-3304");
            Flag(second.PendingHeadlessClients.Single().Arguments, "-uksfTelemetryLaunch=").Should().Be(secondRecord.LaunchId);
            Path.GetFileName(first.ProfilePath).Should().Be("DevRun_11111111");
            Path.GetFileName(second.ProfilePath).Should().Be("DevRun_22222222");
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    private static Action Arm(Action<string> sync)
    {
        var field = typeof(TelemetryDiskSync).GetField("Sync", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (field is null || !typeof(Action<string>).IsAssignableFrom(field.FieldType)) return () => { };
        var previous = field.GetValue(null);
        field.SetValue(null, sync);
        return () => field.SetValue(null, previous);
    }

    private static string Flag(string args, string name) => args.Split(' ').Single(part => part.StartsWith(name, StringComparison.Ordinal))[name.Length..];

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }
}
