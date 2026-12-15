using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ResourceServerStateTests
{
    private static readonly DateTime Start = new(2026, 12, 12, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Latest_fps_skips_a_trailing_gap()
    {
        FpsSeries.Latest([40, 41, -5]).Should().Be(41);
        FpsSeries.Latest([-2, -3]).Should().BeNull();
        FpsSeries.Latest([]).Should().BeNull();
        FpsSeries.Latest(null).Should().BeNull();
    }

    [Fact]
    public void Op_run_takes_the_mission_with_the_longest_overlap()
    {
        var run = Run(RunKinds.Op, Start, Start.AddHours(4));
        var spans = new List<MissionSpan>
        {
            new("Range night", Start.AddMinutes(-10), Start.AddMinutes(20)),
            new("Iron Wake", Start.AddMinutes(30), Start.AddHours(3)),
            new("", Start, Start.AddHours(4))
        };

        MissionSpan.NameFor(run, spans).Should().Be("Iron Wake");
    }

    [Fact]
    public void Untracked_run_has_no_mission_name()
    {
        var run = Run(RunKinds.Untracked, Start, Start.AddHours(2));

        MissionSpan.NameFor(run, [new MissionSpan("Iron Wake", Start, Start.AddHours(2))]).Should().BeNull();
    }

    private static ResourceRun Run(string kind, DateTime start, DateTime end) =>
        new()
        {
            Id = "run",
            Kind = kind,
            Start = start,
            End = end
        };
}
