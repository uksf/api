using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ResourceRunSummaryTests
{
    public static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    public static ArmaSample Server(int? players, int? cpu, int rss) =>
        new()
        {
            Series = "gs:main",
            Label = "Main",
            Run = ArmaClassifier.OpRunKey,
            Managed = true,
            Role = ArmaRoles.Server,
            Players = players,
            Cpu = cpu,
            RssMiB = rss
        };

    public static ArmaSample Headless(int? cpu, int rss) =>
        new()
        {
            Series = "gs:main:hc1",
            Label = "HC1",
            Run = ArmaClassifier.OpRunKey,
            Managed = true,
            Role = ArmaRoles.HeadlessClient,
            Cpu = cpu,
            RssMiB = rss
        };

    public static ArmaSample Untracked(string run, int? cpu, int rss) =>
        new()
        {
            Series = $"proc:{run}",
            Label = run,
            Run = run,
            Role = ArmaRoles.Server,
            Players = 99,
            Cpu = cpu,
            RssMiB = rss
        };

    public static ResourceSample Sample(DateTime at, int hostCpu, int memUsed, params ArmaSample[] arma) =>
        new()
        {
            At = at,
            Interval = 30,
            Host = new HostSample
            {
                Cpus = 4,
                Cpu = hostCpu,
                MemTotalMiB = 10000,
                MemAvailableMiB = 10000 - memUsed
            },
            Arma = [.. arma]
        };

    public static ResourceRun OpRun(DateTime start, DateTime? end) =>
        new()
        {
            Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            Kind = RunKinds.Op,
            RunKey = ArmaClassifier.OpRunKey,
            Start = start,
            End = end,
            LastSeen = end ?? start,
            ExpireAt = DateTime.UtcNow.AddDays(14)
        };

    [Fact]
    public void RunSummary_Should_Take_Peak_Players_And_Average_Load_Within_The_Run()
    {
        var run = OpRun(T0, T0.AddMinutes(2));
        List<ResourceSample> samples =
        [
            Sample(T0.AddMinutes(-1), 400, 9000, Server(80, 900, 9000)),
            Sample(T0, 100, 2000, Server(10, 100, 1000), Headless(50, 500)),
            Sample(T0.AddMinutes(1), 200, 4000, Server(30, 300, 2000), Headless(null, 700), Untracked("other", 900, 5000)),
            Sample(T0.AddMinutes(2), 300, 3000, Server(20, 200, 1500)),
            Sample(T0.AddMinutes(3), 400, 9000, Server(90, 900, 9000))
        ];

        var summary = ResourceRunSummary.Summarise(run, samples, []);

        summary.RunId.Should().Be(run.Id);
        summary.RunEnd.Should().Be(T0.AddMinutes(2));
        summary.Samples.Should().Be(3);
        summary.PeakPlayers.Should().Be(30);
        summary.AvgHostCpuPercent.Should().Be(50);
        summary.AvgHostMemoryMiB.Should().Be(3000);
        summary.AvgArmaCpuCentiCores.Should().Be(217);
        summary.AvgArmaMemoryMiB.Should().Be(1900);
    }

    [Fact]
    public void RunSummary_Should_Match_Untracked_Runs_By_Run_Key()
    {
        var run = new ResourceRun
        {
            Id = "r",
            Kind = RunKinds.Untracked,
            RunKey = "other",
            Start = T0,
            End = T0.AddMinutes(1)
        };

        var summary = ResourceRunSummary.Summarise(run, [Sample(T0, 100, 1000, Server(40, 100, 1000), Untracked("other", 300, 4000))], []);

        summary.PeakPlayers.Should().Be(99);
        summary.AvgArmaCpuCentiCores.Should().Be(300);
        summary.AvgArmaMemoryMiB.Should().Be(4000);
    }

    [Fact]
    public void RunSummary_Should_Return_Nulls_When_No_Samples_Or_No_Player_Counts()
    {
        var run = OpRun(T0, T0.AddMinutes(1));

        var empty = ResourceRunSummary.Summarise(run, [], []);
        var noPlayers = ResourceRunSummary.Summarise(run, [Sample(T0, 100, 1000, Server(null, null, 1000))], []);

        empty.Samples.Should().Be(0);
        empty.PeakPlayers.Should().BeNull();
        empty.AvgHostCpuPercent.Should().BeNull();
        empty.AvgHostMemoryMiB.Should().BeNull();
        empty.AvgArmaCpuCentiCores.Should().BeNull();
        empty.AvgArmaMemoryMiB.Should().BeNull();
        noPlayers.PeakPlayers.Should().BeNull();
        noPlayers.AvgArmaCpuCentiCores.Should().BeNull();
        noPlayers.AvgArmaMemoryMiB.Should().Be(1000);
    }

    [Fact]
    public void RunSummary_Should_Keep_Host_Cpu_Fractional_Until_The_Response()
    {
        var run = OpRun(T0, T0.AddMinutes(10));

        var single = ResourceRunSummary.Summarise(run, [OnCores(T0, 63, 32)], []);
        var mixed = ResourceRunSummary.Summarise(run, [OnCores(T0, 63, 32), OnCores(T0.AddMinutes(1), 1, 32)], []);
        var withGaps = ResourceRunSummary.Summarise(run, [OnCores(T0, 63, 32), OnCores(T0.AddMinutes(1), null, 32), OnCores(T0.AddMinutes(2), 500, 0)], []);

        single.AvgHostCpuPercent.Should().Be(2);
        mixed.AvgHostCpuPercent.Should().Be(1);
        withGaps.AvgHostCpuPercent.Should().Be(2);
        withGaps.Samples.Should().Be(3);
    }

    [Fact]
    public void RunSummary_Should_Sum_Players_Across_Servers_For_The_Peak()
    {
        var run = OpRun(T0, T0.AddMinutes(10));
        var second = Server(15, 100, 1000);
        second.Series = "gs:second";
        second.Label = "Second";

        var summary = ResourceRunSummary.Summarise(
            run,
            [Sample(T0, 100, 1000, Server(10, 100, 1000), second), Sample(T0.AddMinutes(1), 100, 1000, Server(20, 100, 1000))],
            []
        );

        summary.PeakPlayers.Should().Be(25);
    }

    [Fact]
    public void RunSummary_Should_Add_Up_Time_Above_Ninety_Percent_Load()
    {
        var run = OpRun(T0, T0.AddMinutes(10));

        var busy = ResourceRunSummary.Summarise(
            run,
            [OnCores(T0, 360, 4), OnCores(T0.AddSeconds(30), 361, 4), OnCores(T0.AddSeconds(60), 400, 4), OnCores(T0.AddSeconds(90), null, 4)],
            []
        );
        var unknown = ResourceRunSummary.Summarise(run, [OnCores(T0, null, 4)], []);

        busy.BusyHostCpuSeconds.Should().Be(60);
        unknown.BusyHostCpuSeconds.Should().BeNull();
    }

    private static ResourceSample OnCores(DateTime at, int? cpu, int cores)
    {
        var sample = Sample(at, 0, 1000);
        sample.Host.Cpu = cpu;
        sample.Host.Cpus = cores;
        return sample;
    }
}
