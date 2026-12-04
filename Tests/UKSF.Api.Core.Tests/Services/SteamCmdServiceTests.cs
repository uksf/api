using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class SteamCmdServiceTests
{
    [Theory]
    [InlineData("Logging in user 'x' to Steam Public...ERROR (Two-factor code mismatch)")]
    [InlineData("Logging in user 'x'...ERROR (Account Logon Denied)")]
    [InlineData("two-factor CODE MISMATCH")]
    public void IsTransientLoginFailure_ForCodeRejection_ReturnsTrue(string output)
    {
        SteamCmdService.IsTransientLoginFailure(output).Should().BeTrue();
    }

    [Theory]
    [InlineData("Logging in user 'x' to Steam Public...OK\nWaiting for user info...OK")]
    [InlineData("Success! Downloaded item.")]
    [InlineData("")]
    [InlineData(null)]
    public void IsTransientLoginFailure_ForSuccessOrUnrelated_ReturnsFalse(string output)
    {
        SteamCmdService.IsTransientLoginFailure(output).Should().BeFalse();
    }

    [Theory]
    [InlineData("ERROR! Download item 583496184 failed (No Connection).")]
    [InlineData("ERROR! Download item 1981964169 failed (Failure).")]
    [InlineData("steamcmd has been disconnected from steam with result 26 (Request revoked)")]
    [InlineData("Update canceled: Missing game files")]
    [InlineData("ERROR! Timeout downloading item 107410 583496184")]
    [InlineData("ERROR! Download item 123 FAILED (No Connection).")]
    public void IsDownloadFailure_ForFailureOutputs_ReturnsTrue(string output)
    {
        SteamCmdService.IsDownloadFailure(output).Should().BeTrue();
    }

    [Theory]
    [InlineData("Success. Downloaded item 583496184 to \"C:\\Server\\SteamCMD\\steamapps\\workshop\\content\\107410\\583496184\" (123 bytes after 1 chunks).")]
    [InlineData("Logging in user 'x' to Steam Public...OK\nDownloading item 123 ...\nSuccess.")]
    public void IsDownloadFailure_ForSuccessOutputs_ReturnsFalse(string output)
    {
        SteamCmdService.IsDownloadFailure(output).Should().BeFalse();
    }

    private const string LinuxLoginOutput = "WARNING: setlocale('en_US.UTF-8') failed, using locale: 'C'. International characters may not work.\n" +
                                            "Loading Steam API...\u001b[0mOK\n" +
                                            "\u001b[0m\u001b[1mLogging in using username/password.\n" +
                                            "\u001b[0mLogging in user 'x' [U:1:1] to Steam Public...\u001b[0mOK\n" +
                                            "\u001b[0mWaiting for user info...\u001b[0mOK\n";

    [Fact]
    public void CleanOutput_RemovesTheLinuxLocaleWarningAndColourCodes()
    {
        var cleaned = SteamCmdService.CleanOutput(LinuxLoginOutput);

        cleaned.Should()
               .Be(
                   "Loading Steam API...OK\nLogging in using username/password.\nLogging in user 'x' [U:1:1] to Steam Public...OK\nWaiting for user info...OK\n"
               );
        cleaned.Contains("FAILED", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        SteamCmdService.IsDownloadFailure(cleaned).Should().BeFalse();
    }

    [Fact]
    public void CleanOutput_KeepsARealDownloadFailure()
    {
        var cleaned = SteamCmdService.CleanOutput(LinuxLoginOutput + "ERROR! Download item 123 failed (Failure).\n");

        SteamCmdService.IsDownloadFailure(cleaned).Should().BeTrue();
    }

    [Fact]
    public void IsDownloadFailure_ForNullOutput_ReturnsTrue()
    {
        SteamCmdService.IsDownloadFailure(null).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteWithCodeRetry_WhenFirstAttemptSucceeds_DoesNotRetry()
    {
        var calls = 0;
        var retries = 0;

        var result = await SteamCmdService.ExecuteWithCodeRetry(
            () =>
            {
                calls++;
                return Task.FromResult("Logging in user 'x'...OK");
            },
            () => TimeSpan.Zero,
            _ => Task.CompletedTask,
            codeConfigured: true,
            _ => retries++
        );

        result.Should().Contain("OK");
        calls.Should().Be(1);
        retries.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteWithCodeRetry_WhenCodeRejectedThenSucceeds_RetriesWithFreshCode()
    {
        var outputs = new Queue<string>(["ERROR (Two-factor code mismatch)", "Logging in user 'x'...OK"]);
        var calls = 0;
        var retries = 0;

        var result = await SteamCmdService.ExecuteWithCodeRetry(
            () =>
            {
                calls++;
                return Task.FromResult(outputs.Dequeue());
            },
            () => TimeSpan.Zero,
            _ => Task.CompletedTask,
            codeConfigured: true,
            _ => retries++
        );

        result.Should().Contain("OK");
        calls.Should().Be(2);
        retries.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteWithCodeRetry_WhenCodeRejectedPersistently_StopsAtMaxAttempts()
    {
        var calls = 0;

        var result = await SteamCmdService.ExecuteWithCodeRetry(
            () =>
            {
                calls++;
                return Task.FromResult("ERROR (Two-factor code mismatch)");
            },
            () => TimeSpan.Zero,
            _ => Task.CompletedTask,
            codeConfigured: true,
            _ => { }
        );

        result.Should().Contain("Two-factor code mismatch");
        calls.Should().Be(3);
    }

    [Fact]
    public async Task ExecuteWithCodeRetry_WhenNoCodeConfigured_DoesNotRetry()
    {
        var calls = 0;

        await SteamCmdService.ExecuteWithCodeRetry(
            () =>
            {
                calls++;
                return Task.FromResult("ERROR (Account Logon Denied)");
            },
            () => TimeSpan.Zero,
            _ => Task.CompletedTask,
            codeConfigured: false,
            _ => { }
        );

        calls.Should().Be(1);
    }

    [Fact]
    public void SteamCmdEnvironment_OnLinux_PutsTheSteamLibraryUnderTheSteamPath()
    {
        SteamCmdService.SteamCmdEnvironment("/srv/uksf/steamcmd", false).Should().Equal(new Dictionary<string, string> { ["HOME"] = "/srv/uksf/steamcmd" });
    }

    [Fact]
    public void SteamCmdEnvironment_OnWindows_LeavesTheEnvironmentAlone()
    {
        SteamCmdService.SteamCmdEnvironment("C:\\Server\\SteamCMD", true).Should().BeEmpty();
    }
}
