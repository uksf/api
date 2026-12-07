using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class RuleEngineTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private readonly RuleEngine _engine = new();

    private static ResourceSample Sample(double seconds, int interval = 2, Action<ResourceSample> setup = null)
    {
        var sample = new ResourceSample
        {
            At = T0.AddSeconds(seconds),
            Interval = interval,
            Host = new HostSample
            {
                Cpus = 32,
                Cpu = 100,
                MemTotalMiB = 1000,
                MemAvailableMiB = 500
            }
        };
        setup?.Invoke(sample);
        return sample;
    }

    private static Action<ResourceSample> Main(int mainThread, int? players = null, bool managed = false) =>
        sample => sample.Arma.Add(
            new ArmaSample
            {
                Series = "gs:1",
                Label = "Main",
                Managed = managed,
                Role = ArmaRoles.Server,
                MainThread = mainThread,
                Players = players
            }
        );

    private List<ResourceEvent> Run(IEnumerable<ResourceSample> samples) => samples.SelectMany(sample => _engine.Evaluate(sample)).ToList();

    [Fact]
    public void A_main_thread_at_98_percent_fires_red_on_the_sample_that_completes_120_seconds_and_starts_at_the_first()
    {
        Run(Enumerable.Range(0, 59).Select(index => Sample(index * 2, setup: Main(99)))).Should().BeEmpty();

        var fired = _engine.Evaluate(Sample(118, setup: Main(100)));

        fired.Should()
        .ContainSingle()
        .Which.Should()
        .BeEquivalentTo(
            new
            {
                Rule = Rules.ArmaMainThread,
                Level = AlertLevels.Red,
                Start = T0,
                End = (DateTime?)null,
                Peak = 100,
                Label = "Main"
            }
        );
    }

    [Fact]
    public void A_busy_main_thread_below_98_percent_is_not_an_event()
    {
        Run(Enumerable.Range(0, 300).Select(index => Sample(index * 2, setup: Main(95)))).Should().BeEmpty();
    }

    [Fact]
    public void A_dip_below_the_line_resets_the_hold()
    {
        Run(Enumerable.Range(0, 30).Select(index => Sample(index * 2, setup: Main(99))));
        _engine.Evaluate(Sample(60, setup: Main(50)));

        Run(Enumerable.Range(31, 59).Select(index => Sample(index * 2, setup: Main(99)))).Should().BeEmpty();
    }

    [Fact]
    public void An_event_ends_on_the_first_clear_sample_and_reopens_within_60_seconds()
    {
        Action<ResourceSample> Tctl(int tenths) => sample => sample.Host.Tctl = tenths;

        _engine.Evaluate(Sample(0, setup: Tctl(910)));
        var ended = _engine.Evaluate(Sample(2, setup: Tctl(800))).Single();
        ended.End.Should().Be(T0.AddSeconds(2));

        Run(Enumerable.Range(2, 28).Select(index => Sample(index * 2, setup: Tctl(800)))).Should().BeEmpty();
        _engine.Evaluate(Sample(60, setup: Tctl(950))).Should().OnlyContain(item => item.Id == ended.Id);
        ended.End.Should().BeNull();
        ended.Peak.Should().Be(950);

        Run(Enumerable.Range(31, 31).Select(index => Sample(index * 2, setup: Tctl(800))));
        _engine.Evaluate(Sample(124, setup: Tctl(950))).Should().ContainSingle().Which.Id.Should().NotBe(ended.Id);
    }

    [Fact]
    public void A_gap_ends_open_events_at_the_last_sample_and_resets_holds()
    {
        Run(Enumerable.Range(0, 61).Select(index => Sample(index * 2, setup: Main(99))));

        var afterGap = _engine.Evaluate(Sample(160, setup: Main(99)));

        afterGap.Should().ContainSingle().Which.End.Should().Be(T0.AddSeconds(120));
        _engine.Open.Should().BeEmpty();
    }

    [Fact]
    public void Slow_samples_hold_in_whole_intervals()
    {
        Run(Enumerable.Range(0, 3).Select(index => Sample(index * 30, 30, Main(99)))).Should().BeEmpty();
        _engine.Evaluate(Sample(90, 30, Main(99))).Should().ContainSingle().Which.Start.Should().Be(T0);

        var hostCpu = new RuleEngine();
        hostCpu.Evaluate(Sample(0, 30, sample => sample.Host.Cpu = 3200)).Should().BeEmpty();
        hostCpu.Evaluate(Sample(30, 30, sample => sample.Host.Cpu = 3200)).Should().ContainSingle().Which.Start.Should().Be(T0);
    }

    [Fact]
    public void A_managed_server_with_players_and_a_frozen_main_thread_is_stuck_after_60_seconds()
    {
        Run(Enumerable.Range(0, 30).Select(index => Sample(index * 2, setup: Main(0, 20, true)))).Should().ContainSingle(item => item.Rule == Rules.ArmaStuck);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(null, true)]
    [InlineData(20, false)]
    public void The_stuck_rule_needs_known_players_on_a_managed_server(int? players, bool managed)
    {
        Run(Enumerable.Range(0, 40).Select(index => Sample(index * 2, setup: Main(0, players, managed))))
            .Should()
            .NotContain(item => item.Rule == Rules.ArmaStuck);
    }

    [Fact]
    public void Disk_free_is_one_event_that_records_its_highest_level()
    {
        Action<ResourceSample> Free(int freeMiB) =>
            sample => sample.Host.Disks.Add(
                new DiskSample
                {
                    Mount = "/data",
                    TotalMiB = 1000,
                    FreeMiB = freeMiB
                }
            );

        var amber = _engine.Evaluate(Sample(0, setup: Free(100))).Single();
        _engine.Evaluate(Sample(2, setup: Free(40)));
        _engine.Evaluate(Sample(4, setup: Free(120)));

        amber.Should()
        .BeEquivalentTo(
            new
            {
                Rule = Rules.DiskFree,
                Level = AlertLevels.Red,
                Peak = 4,
                End = (DateTime?)null
            }
        );
    }

    private static Action<ResourceSample> Rss(int rss) =>
        sample => sample.Processes.Add(
            new ProcessSample
            {
                Pid = 5,
                Name = "leak",
                RssMiB = rss,
                State = 'S',
                Group = "other"
            }
        );

    [Fact]
    public void Memory_that_rises_and_drops_back_is_not_growth_however_high_each_rise_goes()
    {
        Run(Enumerable.Range(0, 240).Select(index => Sample(index * 30, 30, Rss(index % 16 < 14 ? 500 + index % 16 * 300 : 500)))).Should().BeEmpty();
    }

    [Fact]
    public void Start_up_loading_is_skipped_then_a_low_point_that_climbs_2_GiB_in_an_hour_is_growth()
    {
        Run(Enumerable.Range(0, 30).Select(index => Sample(index * 30, 30, Rss(Math.Min(index * 300, 4000))))).Should().BeEmpty();
        Run(Enumerable.Range(30, 100).Select(index => Sample(index * 30, 30, Rss(4000 + (index - 30) * 30)))).Should().BeEmpty();

        _engine.Evaluate(Sample(130 * 30, 30, Rss(4000 + 100 * 30)))
               .Should()
               .ContainSingle()
               .Which.Should()
               .BeEquivalentTo(new { Rule = Rules.RssGrowth, Label = "leak (5)" });
    }

    [Fact]
    public void Another_process_above_one_core_for_60_seconds_is_amber_but_arma_and_vm_processes_are_not()
    {
        Action<ResourceSample> Busy(string group) =>
            sample =>
            {
                sample.Groups.Add(new GroupSample { Name = "arc", Kind = GroupKinds.Vm });
                sample.Processes.Add(
                    new ProcessSample
                    {
                        Pid = 7,
                        Name = "burn",
                        Cpu = 150,
                        State = 'R',
                        Group = group
                    }
                );
            };

        Run(Enumerable.Range(0, 30).Select(index => Sample(index * 2, setup: Busy("other")))).Should().ContainSingle(item => item.Rule == Rules.ProcessCpu);
        new RuleEngine().Evaluate(Sample(0, 30, Busy("arma"))).Should().BeEmpty();
        var vmEngine = new RuleEngine();
        Enumerable.Range(0, 5).SelectMany(index => vmEngine.Evaluate(Sample(index * 30, 30, Busy("arc")))).Should().BeEmpty();
    }

    [Theory]
    [InlineData("mongod", true)]
    [InlineData("fstrim", false)]
    public void A_process_blocked_on_disk_for_30_seconds_is_amber_except_the_weekly_trim(string name, bool fires)
    {
        Action<ResourceSample> Blocked() =>
            sample => sample.Processes.Add(
                new ProcessSample
                {
                    Pid = 9,
                    Name = name,
                    State = 'D',
                    Group = "other"
                }
            );

        var events = Run(Enumerable.Range(0, 20).Select(index => Sample(index * 2, setup: Blocked())));

        events.Any(item => item.Rule == Rules.DiskSleep).Should().Be(fires);
    }

    [Fact]
    public void Host_cpu_percent_is_centicores_over_online_cpus()
    {
        Run(Enumerable.Range(0, 30).Select(index => Sample(index * 2, setup: sample => sample.Host.Cpu = 2720)))
            .Should()
            .ContainSingle(item => item.Rule == Rules.HostCpu);
        new RuleEngine().Evaluate(Sample(0, 30, sample => sample.Host.Cpu = 2700)).Should().BeEmpty();
    }

    [Fact]
    public void Open_events_appear_as_alerts_on_the_sample()
    {
        var sample = Sample(0, setup: s => s.Host.PsiMemory = 600);

        _engine.Evaluate(sample);

        sample.Alerts.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Rule = Rules.PsiMemory, Level = AlertLevels.Red });
    }
}
