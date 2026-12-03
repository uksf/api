using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ResourceCollectorTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Started = T0.AddHours(-1);

    private readonly List<DateTime> _reads = [];
    private List<ManagedServer> _managed = [];
    private Dictionary<int, RawProcess> _processes = [];

    private ResourceCollector Collector() =>
        new(
            at =>
            {
                _reads.Add(at);
                return new RawSnapshot
                {
                    At = at,
                    Cpus = 1,
                    CpuTotal = new CpuTimes(0, 0),
                    MemTotalBytes = 1,
                    Processes = _processes
                };
            },
            () => _managed,
            new RunTracker([])
        );

    private static RawProcess Arma(int pid, params string[] arguments) =>
        new(pid, "rvMain", 'S', 0, Started, 0, ["/srv/uksf/arma/release/arma3server_x64", .. arguments], "/system.slice/x.service", []);

    private static IEnumerable<(double Seconds, TickResult Result)> Ticks(ResourceCollector collector, double from, double to, bool watched = false)
    {
        for (var seconds = from; seconds <= to; seconds += 2)
        {
            yield return (seconds, collector.Tick(T0.AddSeconds(seconds), watched));
        }
    }

    [Fact]
    public void Idle_without_watchers_takes_only_a_slow_sample_every_30_seconds()
    {
        var results = Ticks(Collector(), 0, 60).Where(tick => tick.Result is not null).ToList();

        results.Select(tick => tick.Seconds).Should().Equal(0, 30, 60);
        results.Should().OnlyContain(tick => tick.Result.Fast == null && tick.Result.Slow.Interval == 30 && !tick.Result.StoreFast);
        _reads.Should().HaveCount(3);
    }

    [Fact]
    public void A_watcher_gets_live_fast_samples_that_are_not_stored()
    {
        var results = Ticks(Collector(), 0, 10, true).ToList();

        results.Should().OnlyContain(tick => tick.Result.Fast.Interval == 2 && !tick.Result.StoreFast);
        results.Select(tick => tick.Result.Slow != null).Should().Equal(true, false, false, false, false, false);
    }

    [Fact]
    public void Untracked_arma_found_on_a_slow_tick_is_stored_fast_until_15_minutes_after_it_exits_while_its_run_ends_at_exit()
    {
        var collector = Collector();
        _processes = new Dictionary<int, RawProcess> { [5] = Arma(5, "-profiles=/srv/rigs/a/x", "-name=Main") };

        var running = Ticks(collector, 0, 4).ToList();
        _processes = [];
        var after = Ticks(collector, 6, 10).ToList();
        var tailEnd = collector.Tick(T0.AddSeconds(4).AddMinutes(15), false);
        var afterTail = collector.Tick(T0.AddSeconds(6).AddMinutes(15), false);

        running.Concat(after).Should().OnlyContain(tick => tick.Result.StoreFast);
        running[0].Result.Runs.Should().ContainSingle().Which.Kind.Should().Be(RunKinds.Untracked);
        after[0].Result.Runs.Should().ContainSingle().Which.End.Should().Be(T0.AddSeconds(4));
        tailEnd.StoreFast.Should().BeTrue();
        afterTail.Should().BeNull();
    }

    [Fact]
    public void A_managed_server_keeps_fast_storage_for_15_minutes_after_it_stops()
    {
        var collector = Collector();
        _managed = [new ManagedServer("1", "Main", new TrackedProcess(5, Started), [], 10, "running")];
        _processes = new Dictionary<int, RawProcess> { [5] = Arma(5) };
        collector.Tick(T0.AddSeconds(1), false).StoreFast.Should().BeTrue();

        _managed = [];
        _processes = [];

        collector.Tick(T0.AddSeconds(1).AddMinutes(15), false).StoreFast.Should().BeTrue();
        collector.Tick(T0.AddSeconds(3).AddMinutes(15), false).Should().BeNull();
    }
}
