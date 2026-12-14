using System;
using System.Text.Json;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class MissionAoGridReferenceTests
{
    [Theory]
    [InlineData(0, 20480, 20480, 100, -100, "010 020")]
    [InlineData(0, 12800, 12288, 100, -100, "010 020")]
    [InlineData(500, 0, 20480, 200, 200, "010 020")]
    public void Warno_grid_round_trips_through_the_ao_position(double offsetX, double offsetY, double worldSize, double stepX, double stepY, string reference)
    {
        var terrain = new DomainTerrain
        {
            Name = "testmap",
            WorldSize = worldSize,
            Grid = new TerrainGrid(offsetX, offsetY, stepX, stepY, 3, 3)
        };
        var ao = MissionAoExtractor.Extract(new MissionAoInput("testmap", terrain, null, $"GR {reference}"), DateTime.UtcNow);

        ao.Source.Should().Be(MissionAoSource.WarnoGrid);
        JsonSerializer.SerializeToElement(ao).GetProperty("Grid").GetString().Should().Be(reference);
    }

    [Fact]
    public void Six_figure_precision_uses_the_terrain_format_width()
    {
        var grid = new TerrainGrid(0, 20480, 10, -10, 4, 4);
        var point = MissionAoGrid.CellCentre(grid, 20480, "010020");

        MissionAoGrid.Reference(grid, 20480, point.X, point.Y).Should().Be("010 020");
    }

    [Theory]
    [InlineData(0, -100)]
    [InlineData(100, 0)]
    public void Invalid_grid_steps_do_not_produce_a_reference(double stepX, double stepY)
    {
        MissionAoGrid.Reference(new TerrainGrid(0, 20480, stepX, stepY, 3, 3), 20480, 1050, 2050).Should().BeNull();
    }

    [Fact]
    public void A_position_without_terrain_grid_data_has_no_grid_reference()
    {
        var terrain = new DomainTerrain { Name = "testmap", WorldSize = 20480 };
        var sibling = new MissionAo
        {
            X = 1050,
            Y = 2050,
            Terrain = "testmap",
            WorldSize = 20480,
            Source = MissionAoSource.MissionMarker
        };
        var ao = MissionAoExtractor.Extract(new MissionAoInput("testmap", terrain, null, "", sibling), DateTime.UtcNow);

        ao.Source.Should().Be(MissionAoSource.SameOperation);
        JsonSerializer.SerializeToElement(ao).GetProperty("Grid").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Terrain_centre_has_no_grid_reference()
    {
        var terrain = new DomainTerrain
        {
            Name = "testmap",
            WorldSize = 20480,
            Grid = new TerrainGrid(0, 20480, 100, -100, 3, 3)
        };
        var ao = MissionAoExtractor.Extract(new MissionAoInput("testmap", terrain, null, ""), DateTime.UtcNow);

        ao.Source.Should().Be(MissionAoSource.Terrain);
        JsonSerializer.SerializeToElement(ao).GetProperty("Grid").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
