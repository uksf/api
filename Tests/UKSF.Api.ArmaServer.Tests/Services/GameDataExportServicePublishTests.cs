using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class GameDataExportServiceTests
{
    private (string Release, string Config, string Settings) RealLauncherRoots()
    {
        var release = NewTempDir();
        SetupVariable("SERVER_PATH_RELEASE", release);
        SetupVariable("MODPACK_PATH_RELEASE", NewTempDir());
        SetupVariable("SERVER_COMMAND_PASSWORD", "password");
        var config = NewTempDir();
        var settings = NewTempDir();
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", config);
        SetupVariable("SERVER_PATH_SETTINGS_EXPORT", settings);
        return (release, config, settings);
    }

    private GameDataExportService SutWithRealLauncher(Action<SyntheticLaunchSpec> whileRunning)
    {
        var synthetic = new Mock<ISyntheticServerLauncher>();
        synthetic.Setup(x => x.Launch(It.IsAny<SyntheticLaunchSpec>()))
                 .Callback(whileRunning)
                 .Returns(new SyntheticLaunchResult(TestProcess.Launched(4242), "profile", "mission"));
        var launcher = new GameDataExportProcessLauncher(synthetic.Object, _variablesService.Object);
        return new GameDataExportService(launcher, _context.Object, _processUtilities.Object, _variablesService.Object, _logger.Object, _gate.Object, 10, 5);
    }

    [Fact]
    public async Task OutputLeftByAnEarlierRun_IsNotPublishedWhenThisRunWritesNothing()
    {
        var (release, config, _) = RealLauncherRoots();
        var output = Directory.CreateDirectory(Path.Combine(release, "uksf_exports")).FullName;
        File.WriteAllText(Path.Combine(output, "config_2.18_uksf-5-23-9.cpp"), CompleteConfig(4096));
        File.WriteAllText(Path.Combine(config, "config_5.23.9.cpp"), "published");

        SutWithRealLauncher(_ => { }).Trigger("5.23.9");
        var persisted = await WaitForPersistedRecord();

        persisted.Status.Should().Be(GameDataExportStatus.FailedNoOutput);
        File.ReadAllText(Path.Combine(config, "config_5.23.9.cpp")).Should().Be("published");
    }

    [Fact]
    public async Task OutputWrittenByThisRun_IsPublished()
    {
        var (release, config, _) = RealLauncherRoots();
        var output = Directory.CreateDirectory(Path.Combine(release, "uksf_exports")).FullName;
        File.WriteAllText(Path.Combine(output, "config_2.18_uksf-5-23-9.cpp"), "stale");

        SutWithRealLauncher(_ => File.WriteAllText(Path.Combine(output, "config_2.20_uksf-5-23-9.cpp"), CompleteConfig(4096))).Trigger("5.23.9");
        var persisted = await WaitForPersistedRecord();

        persisted.Status.Should().Be(GameDataExportStatus.PartialSuccess);
        persisted.GameVersion.Should().Be("2.20");
        File.ReadAllText(Path.Combine(config, "config_5.23.9.cpp")).Should().Be(CompleteConfig(4096));
    }

    [Theory]
    [InlineData("cba_settings_reference_2.20_uksf-5-23-9.json", "{not json but over sixteen bytes", "cba_settings_reference_5.23.9.json", false)]
    [InlineData("config_2.20_uksf-5-23-9.cpp", "", "config_5.23.9.cpp", true)]
    public async Task InvalidNewOutput_LeavesThePreviousPublicationByteIdentical(string sourceName, string content, string destName, bool truncatedConfig)
    {
        var source = NewTempDir();
        var config = NewTempDir();
        var settings = NewTempDir();
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", config);
        SetupVariable("SERVER_PATH_SETTINGS_EXPORT", settings);
        var destination = Path.Combine(truncatedConfig ? config : settings, destName);
        byte[] previous = [0x7B, 0x7D, 0x0A, 0xFF];
        File.WriteAllBytes(destination, previous);
        File.WriteAllText(Path.Combine(source, sourceName), truncatedConfig ? TruncatedConfig(4096) : content);
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), "5.23.9")).Returns(LaunchResult(4242, source, "5-23-9"));

        CreateSutWithFastTimeouts(10, 5).Trigger("5.23.9");
        var persisted = await WaitForPersistedRecord();

        persisted.Status.Should().Be(GameDataExportStatus.FailedTruncated);
        File.ReadAllBytes(destination).Should().Equal(previous);
        Directory.GetFiles(Path.GetDirectoryName(destination)).Should().ContainSingle();
    }

    [Theory]
    [InlineData("config_2.20_uksf-5-23-9.cpp")]
    [InlineData("cba_settings_2.20_uksf-5-23-9.sqf")]
    [InlineData("cba_settings_reference_2.20_uksf-5-23-9.json")]
    public async Task GameVersion_IsReadFromEachExportFileName(string fileName)
    {
        var source = NewTempDir();
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", NewTempDir());
        SetupVariable("SERVER_PATH_SETTINGS_EXPORT", NewTempDir());
        File.WriteAllText(Path.Combine(source, fileName), fileName.StartsWith("config") ? CompleteConfig(4096) : """{"settings":[1,2,3]}""");
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), "5.23.9")).Returns(LaunchResult(4242, source, "5-23-9"));

        CreateSutWithFastTimeouts(10, 5).Trigger("5.23.9");
        var persisted = await WaitForPersistedRecord();

        persisted.Status.Should().Be(GameDataExportStatus.PartialSuccess);
        persisted.GameVersion.Should().Be("2.20");
    }

    [Fact]
    public void RecordWriteThatFails_LeavesAFailedStatus()
    {
        _context.Setup(x => x.Add(It.IsAny<DomainGameDataExport>())).ThrowsAsync(new IOException("mongo down"));
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), "5.23.9")).Returns(LaunchResult(4242, NewTempDir(), "5-23-9"));
        var sut = CreateSutWithFastTimeouts(10, 5);

        var act = () => sut.Trigger("5.23.9");

        act.Should().Throw<IOException>();
        sut.GetStatus().Status.Should().Be(GameDataExportStatus.FailedLaunch);
    }

    [Fact]
    public async Task FinishThatFails_LeavesAFailedStatus()
    {
        _context.Setup(x => x.Replace(It.IsAny<DomainGameDataExport>())).ThrowsAsync(new IOException("mongo down"));
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", NewTempDir());
        SetupVariable("SERVER_PATH_SETTINGS_EXPORT", NewTempDir());
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), "5.23.9")).Returns(LaunchResult(4242, NewTempDir(), "5-23-9"));
        var sut = CreateSutWithFastTimeouts(10, 5);

        sut.Trigger("5.23.9");
        await _released.Task.WaitAsync(TimeSpan.FromSeconds(5));

        sut.GetStatus().Status.Should().Be(GameDataExportStatus.FailedLaunch);
    }
}
