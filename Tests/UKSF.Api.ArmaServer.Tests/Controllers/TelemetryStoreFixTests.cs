using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryStoreFixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-fix", Guid.NewGuid().ToString("N"));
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
    public void VolumeRootSpool_ContainsTheArchive()
    {
        var service = new TelemetryService(_index, Config());
        var volume = Path.GetPathRoot(Path.GetFullPath(_root));
        Action act = () => service.ValidateSpool(volume);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void UnrelatedSpool_IsAllowed()
    {
        var service = new TelemetryService(_index, Config());
        var other = Path.Combine(Path.GetTempPath(), "telemetry-other-" + Guid.NewGuid().ToString("N"));
        Action act = () => service.ValidateSpool(other);
        act.Should().NotThrow();
    }

    [Fact]
    public void AliasAndMissingSuffix_OverlapTheResolvedAncestor()
    {
        var real = Path.Combine(_root, "real");
        var link = Path.Combine(_root, "link");
        Directory.CreateDirectory(real);
        Link(link, real);
        var archive = Path.Combine(link, "notyet", "archive");
        var underLink = new TelemetryService(_index, Config(archive));
        Action linkArchive = () => underLink.ValidateSpool(real);
        linkArchive.Should().Throw<InvalidOperationException>();
        var underReal = new TelemetryService(_index, Config(Path.Combine(real, "notyet", "archive")));
        Action realArchive = () => underReal.ValidateSpool(link);
        realArchive.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Launch_UsesTelemetryDirForRecordAndOverlap()
    {
        var spool = _root + "-spool";
        Directory.CreateDirectory(spool);
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", spool);
        try
        {
            var service = new TelemetryService(_index, Config());
            var launch = TelemetryLaunchSession.Begin("server", Path.Combine(_root + "-exe", "arma.exe"), 0, service);
            var record = service.Launches.All().Should().ContainSingle().Subject;
            record.Slots.Should().ContainSingle().Which.Folder.Should().Be(Path.Combine(Path.GetFullPath(spool), "v3", "server", "dedi", record.LaunchId));
            launch.Decorate("-port=1", "dedi").Should().Contain("-uksfTelemetrySlot=dedi");
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", Path.GetDirectoryName(_root));
            Action overlap = () => TelemetryLaunchSession.Begin("server", Path.Combine(_root + "-exe", "arma.exe"), 0, service);
            overlap.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    [Fact]
    public void Startup_RefusesTelemetryDirOverlappingArchive()
    {
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", Path.GetDirectoryName(_root));
        try
        {
            Action act = () =>
            {
                var service = new TelemetryService(_index, Config());
                new TelemetryStartup(service).StartAsync(CancellationToken.None).GetAwaiter().GetResult();
            };
            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    [Fact]
    public async Task Startup_DeletesOnlyGuidTemps()
    {
        Directory.CreateDirectory(_root);
        var abandoned = Path.Combine(_root, $".{Guid.NewGuid():N}.tmp");
        var kept = Path.Combine(_root, "notes.tmp");
        var objectFile = Path.Combine(_root, new string('a', 64));
        File.WriteAllText(abandoned, "partial");
        File.WriteAllText(kept, "keep");
        File.WriteAllText(objectFile, "object");
        var service = new TelemetryService(_index, Config());
        await new TelemetryStartup(service).StartAsync(CancellationToken.None);
        File.Exists(abandoned).Should().BeFalse();
        File.ReadAllText(kept).Should().Be("keep");
        File.ReadAllText(objectFile).Should().Be("object");
    }

    [Theory]
    [InlineData("SERVER_PATH_RELEASE")]
    [InlineData("SERVER_PATH_RC")]
    [InlineData("SERVER_PATH_DEV")]
    public async Task Startup_RefusesEachConfiguredInstallation(string key)
    {
        var serverRoot = _root + "-server";
        var archive = Path.Combine(serverRoot, "uksf_telemetry", "objects");
        var service = new TelemetryService(_index, Config(archive));
        var variables = new FixedVariables(new Dictionary<string, string> { [key] = serverRoot });
        var act = async () => await new TelemetryStartup(service, variables).StartAsync(CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Startup_AllowsInstallationOutsideTheArchive()
    {
        var serverRoot = _root + "-server";
        Directory.CreateDirectory(serverRoot);
        var service = new TelemetryService(_index, Config());
        var variables = new FixedVariables(
            new Dictionary<string, string>
            {
                ["SERVER_PATH_RELEASE"] = serverRoot,
                ["SERVER_PATH_RC"] = "",
                ["SERVER_PATH_DEV"] = "   "
            }
        );
        var act = async () => await new TelemetryStartup(service, variables).StartAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();
        var executable = ArmaServerExecutable.PathIn(serverRoot);
        var launch = TelemetryLaunchSession.Begin("server", executable, 0, service);
        var record = service.Launches.All().Should().ContainSingle().Subject;
        record.Slots.Should()
              .ContainSingle()
              .Which.Folder.Should()
              .Be(Path.Combine(Path.GetFullPath(serverRoot), "uksf_telemetry", "v3", "server", "dedi", record.LaunchId));
        launch.Decorate("-port=1", "dedi").Should().Contain("-uksfTelemetryServer=server");
    }

    [Fact]
    public async Task Startup_OnWindows_LogsReceiptsAreNotPowerLossDurable()
    {
        var logger = new Mock<IUksfLogger>();
        var warnings = new List<string>();
        logger.Setup(x => x.LogWarning(It.IsAny<string>())).Callback<string>(warnings.Add);
        var service = new TelemetryService(_index, Config());
        await new TelemetryStartup(service, new FixedVariables(), logger.Object).StartAsync(CancellationToken.None);
        if (OperatingSystem.IsWindows()) warnings.Should().Contain(message => message.Contains("receipts are not power-loss durable"));
        else warnings.Should().NotContain(message => message.Contains("receipts are not power-loss durable"));
    }

    private sealed class FixedVariables(Dictionary<string, string> values) : IVariablesService
    {
        public FixedVariables() : this([]) { }

        public DomainVariableItem GetVariable(string key) =>
            values.TryGetValue(key, out var value) ? new DomainVariableItem { Key = key, Item = value } : new DomainVariableItem { Key = key };

        public bool GetFeatureState(string featureKey) => false;
    }

    private static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd());
            return;
        }

        Directory.CreateSymbolicLink(link, target);
    }

    public void Dispose()
    {
        var link = Path.Combine(_root, "link");
        if (Directory.Exists(link)) Directory.Delete(link, false);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
        if (Directory.Exists(_root + "-spool")) Directory.Delete(_root + "-spool", true);
        if (Directory.Exists(_root + "-exe")) Directory.Delete(_root + "-exe", true);
    }
}
