using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public partial class PersistenceConverterTests
{
    private static Dictionary<string, object> BuildMinimalObjectHashmap() =>
        new()
        {
            ["id"] = "",
            ["type"] = "",
            ["position"] = new List<object>
            {
                0.0,
                0.0,
                0.0
            },
            ["vectorDirUp"] = new List<object>
            {
                new List<object>
                {
                    0.0,
                    1.0,
                    0.0
                },
                new List<object>
                {
                    0.0,
                    0.0,
                    1.0
                }
            },
            ["damage"] = 0.0,
            ["fuel"] = 1.0,
            ["turretWeapons"] = new List<object>(),
            ["turretMagazines"] = new List<object>(),
            ["pylonLoadout"] = new List<object>(),
            ["logistics"] = new List<object>
            {
                0.0,
                0.0,
                0.0
            },
            ["attached"] = new List<object>(),
            ["rackChannels"] = new List<object>(),
            ["aceCargo"] = new List<object>(),
            ["inventory"] = new List<object>
            {
                new List<object> { new List<object>(), new List<object>() },
                new List<object> { new List<object>(), new List<object>() },
                new List<object> { new List<object>(), new List<object>() },
                new List<object> { new List<object>(), new List<object>() }
            },
            ["aceFortify"] = new List<object> { false, "WEST" },
            ["aceMedical"] = new List<object>
            {
                0L,
                false,
                false
            },
            ["aceRepair"] = new List<object> { 0L, 0L },
            ["customName"] = ""
        };

    private static Dictionary<string, object> BuildMinimalPlayerHashmap() =>
        new()
        {
            ["position"] = new List<object>
            {
                0.0,
                0.0,
                0.0
            },
            ["vehicleState"] = new List<object>
            {
                "",
                "",
                -1L
            },
            ["direction"] = 0.0,
            ["animation"] = "",
            ["loadout"] = new List<object>
            {
                new List<object>(),
                new List<object>(),
                new List<object>(),
                new List<object>(),
                new List<object>(),
                new List<object>(),
                "",
                "",
                new List<object>(),
                new List<object>
                {
                    "",
                    "",
                    "",
                    "",
                    "",
                    ""
                }
            },
            ["damage"] = 0.0,
            ["aceMedical"] = "{}",
            ["earplugs"] = false,
            ["attachedItems"] = new List<object>(),
            ["radios"] = new List<object>(),
            ["diveState"] = new List<object> { false }
        };

    private static Dictionary<string, object> BuildMinimalSessionHashmap()
    {
        return new Dictionary<string, object>
        {
            { "objects", new List<object>() },
            { "deletedObjects", new List<object>() },
            {
                "dateTime", new List<object>
                {
                    2038L,
                    6L,
                    20L,
                    2L,
                    44L
                }
            },
            { "mapMarkers", new List<object>() },
            { "players", new Dictionary<string, object>() }
        };
    }

    [Fact]
    public void FromHashmap_WithFullSession_ShouldConvertAllCategories()
    {
        var raw = BuildMinimalSessionHashmap();
        raw["objects"] = new List<object> { BuildMinimalObjectHashmap() };
        raw["deletedObjects"] = new List<object> { "deleted_1", "deleted_2" };
        raw["dateTime"] = new List<object>
        {
            2038L,
            6L,
            20L,
            2L,
            44L
        };
        raw["mapMarkers"] = new List<object>
        {
            new List<object>
            {
                "marker_1",
                new List<object> { 100.0, 200.0 },
                "RECTANGLE",
                "hd_dot",
                "Solid",
                new List<object> { 50.0, 50.0 },
                "ColorRed",
                1.0,
                0.0,
                "FOB Alpha"
            }
        };
        raw["players"] = new Dictionary<string, object> { { "76561198068932442", BuildMinimalPlayerHashmap() } };
        raw["uksf_safehouses_state"] = new List<object>
        {
            new List<object>(),
            new List<object>(),
            new List<object>()
        };

        var result = PersistenceConverter.FromHashmap(raw);

        result.Objects.Should().HaveCount(1);
        result.DeletedObjects.Should().HaveCount(2);
        result.DeletedObjects.Should().BeEquivalentTo(new[] { "deleted_1", "deleted_2" });
        result.ArmaDateTime.Should().BeEquivalentTo(new[] { 2038, 6, 20, 2, 44 });
        result.Markers.Should().HaveCount(1);
        result.Players.Should().HaveCount(1);
        result.Players.Should().ContainKey("76561198068932442");
        result.CustomData.Should().ContainKey("uksf_safehouses_state");
    }

    [Fact]
    public void FromHashmap_WithPlayersNestedUnderPlayersKey_ShouldDetectPlayers()
    {
        var raw = BuildMinimalSessionHashmap();
        raw["players"] = new Dictionary<string, object> { { "76561198068932442", BuildMinimalPlayerHashmap() } };
        raw["uksf_arearating_ratingAreas"] = new List<object>();

        var result = PersistenceConverter.FromHashmap(raw);

        result.Players.Should().HaveCount(1);
        result.Players.Should().ContainKey("76561198068932442");
        result.CustomData.Should().ContainKey("uksf_arearating_ratingAreas");
        result.CustomData.Should().NotContainKey("players");
    }

    [Fact]
    public void FromHashmap_WithEmptyPlayers_ShouldReturnEmptyPlayersDictionary()
    {
        var raw = BuildMinimalSessionHashmap();

        var result = PersistenceConverter.FromHashmap(raw);

        result.Players.Should().BeEmpty();
    }

    [Fact]
    public void ToHashmap_RoundTrip_ShouldPreserveData()
    {
        var session = new DomainPersistenceSession
        {
            Objects =
            [
                new PersistenceObject
                {
                    Id = "obj_1",
                    Type = "B_supplyCrate_F",
                    Position = [100.0, 200.0, 0.0],
                    VectorDirUp = [new[] { 0.0, 1.0, 0.0 }, new[] { 0.0, 0.0, 1.0 }]
                }
            ],
            DeletedObjects = ["del_1", "del_2"],
            ArmaDateTime = [2038, 6, 20, 2, 44],
            Markers =
            [
                new PersistenceMarker
                {
                    Name = "marker_1",
                    Position = [100, 200],
                    Shape = "RECTANGLE",
                    Type = "hd_dot",
                    Brush = "Solid",
                    Size = [50, 50],
                    Colour = "ColorRed",
                    Alpha = 1,
                    Direction = 0,
                    Text = "FOB Alpha"
                }
            ],
            Players = new Dictionary<string, PlayerRedeployData>
            {
                {
                    "76561198068932442", new PlayerRedeployData
                    {
                        Position = [150.0, 250.0, 5.0],
                        Direction = 45.0,
                        Animation = "amovpercmstpsnonwnondnon"
                    }
                }
            },
            CustomData = new Dictionary<string, object> { { "uksf_safehouses_state", new List<object> { new List<object>() } } }
        };

        var raw = PersistenceConverter.ToHashmap(session);
        var roundTripped = PersistenceConverter.FromHashmap(raw);

        roundTripped.Objects.Should().HaveCount(1);
        roundTripped.Objects[0].Id.Should().Be("obj_1");
        roundTripped.Objects[0].Type.Should().Be("B_supplyCrate_F");
        roundTripped.DeletedObjects.Should().BeEquivalentTo(new[] { "del_1", "del_2" });
        roundTripped.ArmaDateTime.Should().BeEquivalentTo(new[] { 2038, 6, 20, 2, 44 });
        roundTripped.Markers.Should().HaveCount(1);
        roundTripped.Players.Should().ContainKey("76561198068932442");
        roundTripped.Players["76561198068932442"].Position.Should().BeEquivalentTo(new[] { 150.0, 250.0, 5.0 });
        roundTripped.Players["76561198068932442"].Direction.Should().Be(45.0);
        roundTripped.CustomData.Should().ContainKey("uksf_safehouses_state");
    }
}
