using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ResourceHistoryTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    private static ResourceSample At(double seconds, int interval, int cpu) =>
        new()
        {
            At = T0.AddSeconds(seconds),
            Interval = interval,
            Host = new HostSample
            {
                Cpus = 32,
                Cpu = cpu,
                MemTotalMiB = 100,
                MemAvailableMiB = 40
            }
        };

    private static long Ms(double seconds) => new DateTimeOffset(T0.AddSeconds(seconds)).ToUnixTimeMilliseconds();

    [Fact]
    public void Slow_samples_fill_only_where_there_is_no_fast_data()
    {
        var fast = new[] { At(60, 2, 0), At(62, 2, 0) };
        var slow = new[] { At(0, 30, 0), At(30, 30, 0), At(61, 30, 0), At(120, 30, 0) };

        ResourceHistory.Merge(fast, slow).Select(sample => sample.At.Subtract(T0).TotalSeconds).Should().Equal(0, 60, 62, 120);
    }

    [Fact]
    public void Host_cpu_is_a_percentage_and_a_gap_inserts_a_break()
    {
        var history = ResourceHistory.Build([At(0, 2, 3200), At(2, 2, 1600), At(20, 2, 320)], T0, T0.AddMinutes(1));

        history.Times.Should().Equal(Ms(0), Ms(2), Ms(4), Ms(20));
        history.Series["host.cpu"].Avg.Should().Equal(100, 50, null, 10);
        history.Series["host.memory"].Avg.Should().Equal(60, 60, null, 60);
        history.Downsampled.Should().BeFalse();
    }

    [Fact]
    public void Many_samples_are_bucketed_with_min_max_and_average()
    {
        var samples = Enumerable.Range(0, 8).Select(index => At(index * 2, 2, (index + 1) * 320)).ToList();

        var history = ResourceHistory.Build(samples, T0, T0.AddSeconds(16), 4);

        history.Downsampled.Should().BeTrue();
        history.Times.Should().Equal(Ms(0), Ms(4), Ms(8), Ms(12));
        history.Series["host.cpu"].Min.Should().Equal(10, 30, 50, 70);
        history.Series["host.cpu"].Max.Should().Equal(20, 40, 60, 80);
        history.Series["host.cpu"].Avg.Should().Equal(15, 35, 55, 75);
    }
}
