using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class MissionAoGridAndBoundsTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 18, 0, 0, DateTimeKind.Utc);

    private static DomainTerrain Terrain(TerrainGrid grid, double worldSize = 20480, List<TerrainPlace> places = null) =>
        new()
        {
            Name = "testmap",
            WorldSize = worldSize,
            Grid = grid,
            Places = places ?? []
        };

    private static MissionAo Extract(DomainTerrain terrain, string warno = "", string sqm = null) =>
        MissionAoExtractor.Extract(new MissionAoInput("testmap", terrain, sqm is null ? null : SqmParser.Parse(sqm), warno), Now);

    private static string MarkerSqm(string position, string a = "100", string b = "100") =>
        $"class Mission{{class Entities{{class Item0{{dataType=\"Marker\";position[]={{{position}}};name=\"ao\";markerType=\"ELLIPSE\";a={a};b={b};}};" +
        "class Item1{dataType=\"Object\";class PositionInfo{position[]={3000,0,3000};};isPlayable=1;type=\"B_Soldier_F\";};};};";

    [Theory]
    [InlineData("GR 010 020", 1050, 2050)]
    [InlineData("GR 0102 0204", 1025, 2045)]
    [InlineData("GR 01020 02040", 1020.5, 2040.5)]
    [InlineData("GR 010\u00A0020", 1050, 2050)]
    public void Standard_grids_convert_to_the_cell_centre(string warno, double x, double y)
    {
        var ao = Extract(Terrain(new TerrainGrid(0, 20480, 100, -100, 3, 3)), warno);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = x,
                Y = y,
                Source = MissionAoSource.WarnoGrid
            }
        );
    }

    [Fact]
    public void A_shifted_grid_origin_moves_the_position()
    {
        var ao = Extract(Terrain(new TerrainGrid(0, 12800, 100, -100, 3, 3), 12288), "GR 010 020");

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 1050,
                Y = 1538,
                Source = MissionAoSource.WarnoGrid
            }
        );
    }

    [Fact]
    public void A_non_unit_grid_step_scales_the_position()
    {
        var ao = Extract(Terrain(new TerrainGrid(0, 20480, 200, -200, 3, 3)), "GR 010 020");

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 2100,
                Y = 4100,
                Source = MissionAoSource.WarnoGrid
            }
        );
    }

    [Fact]
    public void A_reversed_northing_counts_down_from_the_top()
    {
        var ao = Extract(Terrain(new TerrainGrid(0, 0, 100, 100, 3, 3)), "GR 010 020");

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 1050,
                Y = 18430,
                Source = MissionAoSource.WarnoGrid
            }
        );
    }

    [Fact]
    public void An_unknown_grid_is_not_converted_and_the_next_source_is_used()
    {
        var ao = Extract(Terrain(null), "GR 010 020");

        ao.Source.Should().Be(MissionAoSource.Terrain);
    }

    [Theory]
    [InlineData("Start at GR 999 999 then move to GR 010 020")]
    [InlineData("Start at GR 01\u0662 345 then move to GR 010 020")]
    public void An_unusable_first_reference_is_skipped_for_a_later_valid_one(string warno)
    {
        var ao = Extract(Terrain(new TerrainGrid(0, 20480, 100, -100, 3, 3)), warno);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 1050,
                Y = 2050,
                Source = MissionAoSource.WarnoGrid
            }
        );
    }

    [Theory]
    [InlineData("NaN,0,5000")]
    [InlineData("5000,0,Infinity")]
    [InlineData("-50,0,5000")]
    [InlineData("1e308,0,5000")]
    public void A_marker_with_an_invalid_position_falls_through_to_player_starts(string position)
    {
        var ao = Extract(Terrain(null), sqm: MarkerSqm(position));

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 3000,
                Y = 3000,
                Source = MissionAoSource.MissionPlayerStart
            }
        );
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("1e308")]
    [InlineData("-5")]
    public void A_marker_with_invalid_dimensions_falls_through_to_player_starts(string size)
    {
        var ao = Extract(Terrain(null), sqm: MarkerSqm("5000,0,5000", size, size));

        ao.Source.Should().Be(MissionAoSource.MissionPlayerStart);
    }

    [Fact]
    public void Player_starts_with_non_finite_coordinates_are_ignored()
    {
        const string sqm = "class Mission{class Entities{" +
                           "class Item0{dataType=\"Object\";class PositionInfo{position[]={Infinity,0,4000};};isPlayable=1;type=\"B_Soldier_F\";};" +
                           "class Item1{dataType=\"Object\";class PositionInfo{position[]={4000,0,4000};};isPlayable=1;type=\"B_Soldier_F\";};};};";

        var ao = Extract(null, sqm: sqm);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 4000,
                Y = 4000,
                Radius = 0,
                Source = MissionAoSource.MissionPlayerStart
            }
        );
    }

    [Fact]
    public void Places_whose_derived_radius_overflows_fall_through_to_the_terrain()
    {
        var terrain = Terrain(null, places: [new TerrainPlace("Far Town", "NameCity", 1e308, 1e308, 1e308)]);

        var ao = Extract(terrain, "Mission:\nTake Far Town\n");

        ao.Source.Should().Be(MissionAoSource.Terrain);
    }

    [Fact]
    public void A_terrain_with_a_non_finite_size_gives_no_ao()
    {
        Extract(Terrain(null, double.NaN)).Should().BeNull();
    }

    [Fact]
    public void An_intro_marker_does_not_win_over_the_playable_mission_marker()
    {
        const string sqm =
            "class Intro{class Entities{class Item0{dataType=\"Marker\";position[]={100,0,100};name=\"ao_intro\";markerType=\"ELLIPSE\";a=900;b=900;};};};" +
            "class Mission{class Entities{class Item0{dataType=\"Marker\";position[]={6000,0,7000};name=\"ao\";markerType=\"ELLIPSE\";a=300;b=200;};};};" +
            "class OutroWin{class Entities{class Item0{dataType=\"Object\";class PositionInfo{position[]={9000,0,9000};};isPlayable=1;};};};";

        var ao = Extract(null, sqm: sqm);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 6000,
                Y = 7000,
                Radius = 300,
                Source = MissionAoSource.MissionMarker
            }
        );
    }

    [Fact]
    public void Outro_players_are_not_player_starts()
    {
        const string sqm = "class Mission{class Entities{class Item0{dataType=\"Object\";class PositionInfo{position[]={2000,0,2000};};isPlayable=1;};};};" +
                           "class OutroLoose{class Entities{class Item0{dataType=\"Object\";class PositionInfo{position[]={9000,0,9000};};isPlayable=1;};};};";

        var ao = Extract(null, sqm: sqm);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 2000,
                Y = 2000,
                Radius = 0,
                Source = MissionAoSource.MissionPlayerStart
            }
        );
    }

    [Fact]
    public void Top_level_and_nested_eden_player_flags_both_count()
    {
        const string sqm = "class Mission{class Entities{" +
                           "class Item0{dataType=\"Object\";class PositionInfo{position[]={2000,0,2000};};isPlayer=1;};" +
                           "class Item1{dataType=\"Object\";class PositionInfo{position[]={4000,0,2000};};class Attributes{isPlayable=1;};};};};";

        var ao = Extract(null, sqm: sqm);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 3000,
                Y = 2000,
                Radius = 1000,
                Source = MissionAoSource.MissionPlayerStart
            }
        );
    }

    [Fact]
    public void A_legacy_headless_client_away_from_the_origin_is_not_a_player_start()
    {
        const string sqm = "class Mission{class Groups{class Item0{class Vehicles{" +
                           "class Item0{position[]={2000,0,2000};vehicle=\"B_Soldier_F\";player=\"PLAY CDG\";};" +
                           "class Item1{position[]={8000,0,8000};vehicle=\"HeadlessClient_F\";player=\"PLAY CDG\";};};};};};";

        var ao = Extract(null, sqm: sqm);

        ao.Should()
        .BeEquivalentTo(
            new
            {
                X = 2000,
                Y = 2000,
                Radius = 0,
                Source = MissionAoSource.MissionPlayerStart
            }
        );
    }
}
