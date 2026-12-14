using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class GameDataExportServiceTests
{
    [Fact]
    public async Task Trigger_WhenTheTimedOutPidWasReused_DoesNotOpenOrKillTheStranger()
    {
        var outDir = NewTempDir();
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", NewTempDir());
        SetupVariable("SERVER_PATH_SETTINGS_EXPORT", NewTempDir());
        await File.WriteAllTextAsync(Path.Combine(outDir, "config_2.20_uksf-5-23-9.cpp"), TruncatedConfig(2048));
        _launcher.Setup(x => x.Launch("5.23.9")).Returns(LaunchResult(4242, outDir, "5-23-9"));
        _processUtilities.Setup(x => x.IsProcessAlive(4242)).Returns(true);
        TestProcess.Sight(TestProcess.Reused(TestProcess.Launched(4242).Tracked));

        var sut = CreateSutWithFastTimeouts(pollMs: 100, timeoutSeconds: 1);
        sut.Trigger("5.23.9");

        var persisted = await WaitForPersistedRecord(maxWaitMs: 10000);
        persisted.Status.Should().Be(GameDataExportStatus.FailedTimeout);
        _processUtilities.Verify(x => x.FindProcessById(4242), Times.Never);
        _processUtilities.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
    }
}
