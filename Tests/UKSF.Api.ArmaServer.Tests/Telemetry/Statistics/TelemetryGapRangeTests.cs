using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryGapRangeTests
{
    [Fact]
    public void A_server_segment_hole_is_one_range()
    {
        var result = Build(new SegmentWriter().At(0).Row(20), (1, 1), (1, 3));

        OneHole(result.Mission.Gaps, 1, 2, 2);
    }

    [Fact]
    public void An_archived_producer_without_a_join_has_one_segment_range()
    {
        var result = Build(new SegmentWriter("run", 8, 1).At(1).Pose("2:1", 0, 0, 0), (8, 1), (8, 4));

        OneHole(result.Mission.Gaps, 8, 2, 3);
        result.Mission.Gaps.Should().NotContain(gap => gap.Reason == "producer-missing");
    }

    [Fact]
    public void Repeated_joins_do_not_duplicate_a_segment_hole()
    {
        var server = new SegmentWriter().At(0)
                                        .Row(26, 5, 2, "76561198000000000", "Alpha", "client")
                                        .Row(26, 5, 2, "76561198000000000", "Alpha", "client")
                                        .At(2)
                                        .Row(20);
        var result = Build(server, new SegmentWriter("run", 5, 1).At(1).Pose("2:1", 0, 0, 0), (5, 1), (5, 3));

        OneHole(result.Mission.Gaps, 5, 2, 2);
    }

    [Fact]
    public void A_wide_segment_hole_is_one_range()
    {
        var result = Build(new SegmentWriter("run", 5, 1).At(1).Pose("2:1", 0, 0, 0), (5, 1), (5, 4001));

        OneHole(result.Mission.Gaps, 5, 2, 4000);
        result.Mission.Gaps.Count(gap => gap.Reason == "segment-missing").Should().Be(1);
    }

    [Fact]
    public void A_late_segment_fill_removes_the_range_and_keeps_the_other_warnings()
    {
        var server = new SegmentWriter().At(0)
                                        .Row(26, 5, 2, "76561198000000000", "Alpha", "client")
                                        .Row(26, 9, 3, "76561198000000001", "Bravo", "client")
                                        .At(10)
                                        .Row(42, "medical", 0)
                                        .At(70)
                                        .Row(42, "medical", 1)
                                        .At(80)
                                        .Row(27, 9)
                                        .Row(42, "status", 0)
                                        .Row(20);
        var client = new SegmentWriter("run", 5, 1).At(1).Pose("2:1", 0, 0, 0);
        var holed = Build(server, client, (1, 1), (5, 1), (5, 3));

        OneHole(holed.Mission.Gaps, 5, 2, 2);
        Warnings(holed.Mission.Gaps);

        var filled = Build(server, client, (1, 1), (5, 1), (5, 2), (5, 3));
        filled.Mission.Gaps.Should().NotContain(gap => gap.Reason == "segment-missing");
        Warnings(filled.Mission.Gaps);
    }

    private static void Warnings(IEnumerable<StatisticsGap> gaps)
    {
        gaps.Should()
        .ContainEquivalentOf(
            new StatisticsGap
            {
                Reason = "producer-missing",
                Producer = 9,
                From = SegmentWriter.TimeOf(0),
                To = SegmentWriter.TimeOf(80)
            }
        );
        gaps.Should()
        .ContainEquivalentOf(
            new StatisticsGap
            {
                Reason = "area-off",
                Producer = 1,
                Area = "medical",
                From = SegmentWriter.TimeOf(10),
                To = SegmentWriter.TimeOf(70)
            }
        );
        gaps.Should()
        .ContainEquivalentOf(
            new StatisticsGap
            {
                Reason = "area-off",
                Producer = 1,
                Area = "status",
                From = SegmentWriter.TimeOf(80)
            }
        );
    }

    private static void OneHole(IReadOnlyList<StatisticsGap> gaps, int producer, int from, int to)
    {
        var holes = gaps.Where(gap => gap.Reason == "segment-missing" && gap.Producer == producer).ToList();
        holes.Count.Should().Be(1, $"producer {producer} segment hole {from}-{to}, found {holes.Count} segment-missing gaps");
        var hole = holes[0];
        var start = hole.GetType().GetProperty("SegmentFrom")?.GetValue(hole);
        var end = hole.GetType().GetProperty("SegmentTo")?.GetValue(hole);
        $"{start}-{end}".Should().Be($"{from}-{to}", $"producer {producer} segment range");
    }

    private static TelemetryStatisticsResult Build(SegmentWriter writer, params (int Producer, int SegNo)[] coverage) =>
        TelemetryStatistics.BuildReaders([() => writer.Rows()], coverage);

    private static TelemetryStatisticsResult Build(SegmentWriter server, SegmentWriter client, params (int Producer, int SegNo)[] coverage) =>
        TelemetryStatistics.BuildReaders([() => server.Rows(), () => client.Rows()], coverage);
}
