using System;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class MissionAoExtractorTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 18, 0, 0, DateTimeKind.Utc);

    private static MissionAo Extract(string sqm, string warnoDelta, DomainTerrain terrain = null) =>
        MissionAoExtractor.Extract(new MissionAoInput("brf_sumava", terrain, sqm is null ? null : SqmParser.Parse(sqm), WarnoText.FromDelta(warnoDelta)), Now);

    [Fact]
    public void An_ao_area_marker_in_the_mission_file_wins_over_a_warno_grid()
    {
        var ao = Extract(MissionAoSamples.EdenSqm, MissionAoSamples.GridWarnoDelta, MissionAoSamples.Terrain());

        ao.Should()
        .BeEquivalentTo(
            new MissionAo
            {
                Name = "Gliniska",
                X = 10732.552,
                Y = 8977.4355,
                Radius = 750,
                Terrain = "brf_sumava",
                Grid = "107 089",
                WorldSize = 20480,
                Source = MissionAoSource.MissionMarker,
                ComputedAt = Now
            }
        );
    }

    [Fact]
    public void A_warno_grid_reference_gives_the_position_and_the_nearest_named_place()
    {
        var ao = Extract(null, MissionAoSamples.GridWarnoDelta, MissionAoSamples.Terrain());

        ao.Name.Should().Be("Krasno");
        ao.X.Should().Be(4515);
        ao.Y.Should().Be(11235);
        ao.Radius.Should().BeNull();
        ao.Source.Should().Be(MissionAoSource.WarnoGrid);
    }

    [Theory]
    [InlineData("Move to grid 045112 now", 4550, 11250)]
    [InlineData("RV at GR: 04512 11234", 4512.5, 11234.5)]
    public void Six_and_ten_figure_grids_convert_to_the_cell_centre(string text, double x, double y)
    {
        var ao = Extract(null, text, MissionAoSamples.Terrain());

        ao.X.Should().Be(x);
        ao.Y.Should().Be(y);
        ao.Source.Should().Be(MissionAoSource.WarnoGrid);
        ao.Terrain.Should().Be("brf_sumava");
        ao.WorldSize.Should().Be(20480);
    }

    [Fact]
    public void Times_and_dates_in_a_warno_are_not_read_as_grids()
    {
        Extract(null, "17/10/26\nOrders:\n1900 commanders\n1930 all others").Should().BeNull();
    }

    [Fact]
    public void Place_names_in_the_warno_mission_section_set_the_ao_ignoring_diacritics_and_other_sections()
    {
        var ao = Extract(null, MissionAoSamples.PlaceWarnoDelta, MissionAoSamples.Terrain());

        ao.Name.Should().Be("Lipová Lhota");
        ao.X.Should().Be(5500);
        ao.Y.Should().Be(6000);
        ao.Radius.Should().Be(800);
        ao.Source.Should().Be(MissionAoSource.WarnoPlace);
    }

    [Fact]
    public void A_place_name_written_as_one_word_matches_a_two_word_terrain_name()
    {
        var ao = Extract(
            null,
            "Mission: \nCapture the towns S of Malybor in order to create a buffer.\n\nOrders: \n1900 commanders",
            MissionAoSamples.Terrain()
        );

        ao.Name.Should().Be("Malý Bor");
        ao.X.Should().Be(9000);
        ao.Y.Should().Be(9500);
    }

    [Fact]
    public void Without_a_terrain_gazetteer_place_names_give_no_ao()
    {
        Extract(null, MissionAoSamples.PlaceWarnoDelta).Should().BeNull();
    }

    [Fact]
    public void Playable_unit_starts_are_the_last_resort_and_skip_headless_clients()
    {
        var ao = Extract(MissionAoSamples.PlayersOnlySqm, MissionAoSamples.PlaceWarnoDelta);

        ao.X.Should().Be(7320);
        ao.Y.Should().Be(6320);
        ao.Radius.Should().BeApproximately(28.28, 0.01);
        ao.Source.Should().Be(MissionAoSource.MissionPlayerStart);
    }

    [Fact]
    public void A_legacy_markers_class_named_ao_is_read()
    {
        var ao = Extract(MissionAoSamples.LegacySqm, "");

        ao.X.Should().Be(19447.301);
        ao.Y.Should().Be(19256.711);
        ao.Radius.Should().Be(600);
        ao.Name.Should().BeNull();
        ao.Source.Should().Be(MissionAoSource.MissionMarker);
    }

    [Fact]
    public void Nothing_to_read_and_no_terrain_gives_no_ao()
    {
        Extract(null, null).Should().BeNull();
    }

    [Fact]
    public void Warno_text_keeps_text_inserts_and_drops_embedded_images()
    {
        WarnoText.FromDelta("""{"ops":[{"insert":"Capture "},{"insert":{"image":"data:image/png;base64,AA=="}},{"insert":"Malybor\n"}]}""")
                 .Should()
                 .Be("Capture Malybor\n");
        WarnoText.FromDelta("plain text warno").Should().Be("plain text warno");
    }
}
