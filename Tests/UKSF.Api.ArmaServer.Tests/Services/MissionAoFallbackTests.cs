using System;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class MissionAoFallbackTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 18, 0, 0, DateTimeKind.Utc);

    private static readonly MissionAo SiblingAo = new()
    {
        Name = "Gliniska",
        X = 10732,
        Y = 8977,
        Radius = 750,
        Terrain = "brf_sumava",
        WorldSize = 20480,
        Source = MissionAoSource.MissionMarker
    };

    [Fact]
    public void A_mission_without_its_own_sources_takes_the_ao_of_another_mission_in_the_operation()
    {
        var ao = MissionAoExtractor.Extract(new MissionAoInput("brf_sumava", MissionAoSamples.Terrain(), null, "", SiblingAo), Now);

        ao.Should()
        .BeEquivalentTo(
            new MissionAo
            {
                Name = "Gliniska",
                X = 10732,
                Y = 8977,
                Radius = 750,
                Terrain = "brf_sumava",
                Grid = "107 089",
                WorldSize = 20480,
                Source = MissionAoSource.SameOperation,
                ComputedAt = Now
            }
        );
    }

    [Fact]
    public void Without_an_operation_ao_the_terrain_centre_and_display_name_are_used()
    {
        var terrain = MissionAoSamples.Terrain();
        terrain.DisplayName = "Šumava";

        var ao = MissionAoExtractor.Extract(new MissionAoInput("brf_sumava", terrain, null, ""), Now);

        ao.Should()
        .BeEquivalentTo(
            new MissionAo
            {
                Name = "Šumava",
                X = 10240,
                Y = 10240,
                Radius = 10240,
                Terrain = "brf_sumava",
                WorldSize = 20480,
                Source = MissionAoSource.Terrain,
                ComputedAt = Now
            }
        );
    }

    [Fact]
    public void Without_a_display_name_the_terrain_fallback_is_named_after_the_mission_file_map_suffix()
    {
        var ao = MissionAoExtractor.Extract(new MissionAoInput("brf_sumava", MissionAoSamples.Terrain(), null, ""), Now);

        ao.Name.Should().Be("brf_sumava");
        ao.Source.Should().Be(MissionAoSource.Terrain);
        ((int)ao.Source).Should().Be(4);
    }

    [Fact]
    public void Without_a_known_terrain_there_is_no_ao()
    {
        MissionAoExtractor.Extract(new MissionAoInput("unknownmap", null, null, ""), Now).Should().BeNull();
    }

    [Fact]
    public void The_operation_ao_is_tried_before_the_terrain()
    {
        var ao = MissionAoExtractor.Extract(new MissionAoInput("brf_sumava", MissionAoSamples.Terrain(), null, "", SiblingAo), Now);

        ao.Source.Should().Be(MissionAoSource.SameOperation);
        ((int)ao.Source).Should().Be(5);
    }

    [Fact]
    public void Siblings_with_conflicting_terrains_give_no_borrowed_terrain_in_either_order()
    {
        DomainMission fileless = new() { Id = "c", OperationId = "op" };
        DomainMission altis = new()
        {
            Id = "a",
            OperationId = "op",
            MissionName = "one.Altis.pbo"
        };
        DomainMission stratis = new()
        {
            Id = "b",
            OperationId = "op",
            MissionName = "two.Stratis.pbo"
        };

        MissionAoInputs.TerrainName(fileless, [altis, stratis]).Should().BeNull();
        MissionAoInputs.TerrainName(fileless, [stratis, altis]).Should().BeNull();
        MissionAoInputs.TerrainName(fileless, [altis, new DomainMission { MissionName = "three.altis.pbo" }]).Should().Be("altis");
    }
}
