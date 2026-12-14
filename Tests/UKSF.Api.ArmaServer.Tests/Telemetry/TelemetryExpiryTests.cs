using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryExpiryTests : IDisposable
{
    private readonly TelemetrySpool _spool = new();

    private TrackedProcess StartedTenDaysAgo => new(4242, _spool.Clock.Now.UtcDateTime.AddDays(-10), "boot-a", 900);

    private (string Folder, string Source) UncopyableExitedLaunch()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(StartedTenDaysAgo);
        return (launch.Folder, _spool.Write(launch, "run", 1, "1.open", Encoding.UTF8.GetBytes("no header\n")));
    }

    [Fact]
    public async Task ExpiryRunsFromTheFirstSeenExit_NotFromProcessStart()
    {
        var (folder, source) = UncopyableExitedLaunch();

        await _spool.Pass();

        File.Exists(source).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Single().ExitSeenAt.Should().Be(_spool.Clock.Now.UtcDateTime);
        _spool.Clock.Now = _spool.Clock.Now.AddDays(3).AddMinutes(-1);
        await _spool.Pass();
        File.Exists(source).Should().BeTrue();
        _spool.Clock.Now = _spool.Clock.Now.AddMinutes(2);
        await _spool.Pass();
        Directory.Exists(folder).Should().BeFalse();
        _spool.Service.Launches.Read().Items.Should().BeEmpty();
        _spool.Warnings.Should().Contain(x => x.Contains("was not copied within 3 days"));
    }

    [Fact]
    public async Task PendingWarning_IsSentOncePerDay()
    {
        var (_, source) = UncopyableExitedLaunch();
        int Sent() => _spool.Warnings.Count(x => x.Contains(source));

        await _spool.Pass();
        await _spool.Pass();
        var firstDay = Sent();
        _spool.Clock.Now = _spool.Clock.Now.AddDays(1);
        await _spool.Pass();

        firstDay.Should().Be(1);
        Sent().Should().Be(2);
    }

    [Fact]
    public async Task IncompleteLaunchRecord_BlocksExpiredDeletion()
    {
        var (folder, _) = UncopyableExitedLaunch();
        await _spool.Pass();
        File.WriteAllText(Path.Combine(_spool.State, "broken.json"), "{}");
        _spool.Clock.Now = _spool.Clock.Now.AddDays(4);

        await _spool.Pass();

        Directory.Exists(folder).Should().BeTrue();
        _spool.Warnings.Should().Contain(x => x.Contains("launch state is incomplete"));
    }

    [Fact]
    public async Task UnreadableStateFile_BlocksExpiredDeletion()
    {
        var (folder, _) = UncopyableExitedLaunch();
        await _spool.Pass();
        File.WriteAllText(Path.Combine(_spool.State, "torn.json"), "{\"LaunchId\":");
        _spool.Clock.Now = _spool.Clock.Now.AddDays(4);

        await _spool.Pass();

        Directory.Exists(folder).Should().BeTrue();
    }

    [Fact]
    public async Task LaunchFolderHoldingAnotherSpool_IsNotDeleted()
    {
        var (folder, _) = UncopyableExitedLaunch();
        await _spool.Pass();
        var nested = Path.Combine(folder, "nested-spool");
        _spool.Launch(new TrackedProcess(5151, _spool.Clock.Now.UtcDateTime, "boot-a", 1), nested);
        _spool.Clock.Now = _spool.Clock.Now.AddDays(4);

        await _spool.Pass();

        Directory.Exists(nested).Should().BeTrue();
    }

    [Fact]
    public async Task ExitedLaunchWithoutAFolder_IsDone()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(StartedTenDaysAgo);
        Directory.Delete(launch.Folder);

        await _spool.Pass();

        _spool.Service.Launches.Read().Items.Should().BeEmpty();
    }

    public void Dispose() => _spool.Dispose();
}
