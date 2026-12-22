using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public partial class PersistenceConverterTests
{
    [Fact]
    public void ToHashmap_ShouldUseNestedPlayersKey()
    {
        var session = new DomainPersistenceSession
        {
            Players = new Dictionary<string, PlayerRedeployData>
            {
                {
                    "76561198068932442", new PlayerRedeployData
                    {
                        Position = [0.0, 0.0, 0.0],
                        Direction = 0.0,
                        Animation = ""
                    }
                }
            }
        };

        var raw = PersistenceConverter.ToHashmap(session);

        raw.Should().ContainKey("players");
        raw.Should().NotContainKey("76561198068932442");
        var playersDict = raw["players"] as Dictionary<string, object>;
        playersDict.Should().NotBeNull();
        playersDict!.Should().ContainKey("76561198068932442");
    }

    [Fact]
    public void ToHashmap_ShouldUsePlainKeys()
    {
        var session = new DomainPersistenceSession();

        var raw = PersistenceConverter.ToHashmap(session);

        raw.Should().ContainKey("objects");
        raw.Should().ContainKey("deletedObjects");
        raw.Should().ContainKey("dateTime");
        raw.Should().ContainKey("mapMarkers");
        raw.Should().ContainKey("players");
        raw.Should().NotContainKey("uksf_persistence_objects");
        raw.Should().NotContainKey("uksf_persistence_deletedObjects");
        raw.Should().NotContainKey("uksf_persistence_dateTime");
        raw.Should().NotContainKey("uksf_persistence_mapMarkers");
    }

    [Fact]
    public void RoundTrip_WithMarkers_ShouldPreserveBothFormats()
    {
        var standardMarker = new List<object>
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
        };
        var polylineMarker = new List<object>
        {
            "marker_2",
            new List<object>
            {
                0.0,
                0.0,
                0.0
            },
            "POLYLINE",
            "ColorBlue",
            0.8,
            new List<object>
            {
                100.0,
                200.0,
                300.0,
                400.0
            }
        };
        var raw = BuildMinimalSessionHashmap();
        raw["mapMarkers"] = new List<object> { standardMarker, polylineMarker };

        var rawRoundTripped = PersistenceConverter.ToHashmap(PersistenceConverter.FromHashmap(raw));

        rawRoundTripped["mapMarkers"].Should().BeEquivalentTo(new List<object> { standardMarker, polylineMarker }, o => o.WithStrictOrdering());
    }

    [Fact]
    public void FromHashmap_WithRealObjectData_ShouldRoundTrip()
    {
        var realObject = new Dictionary<string, object>
        {
            ["id"] = "uksf_resupply_r4_728144_65204",
            ["type"] = "uksf_resupply_r4",
            ["position"] = new List<object>
            {
                11614.5,
                3722.82,
                20.8851
            },
            ["vectorDirUp"] = new List<object>
            {
                new List<object>
                {
                    -0.656394,
                    -0.754382,
                    0.00731854
                },
                new List<object>
                {
                    0.00356233,
                    0.00660148,
                    0.999972
                }
            },
            ["damage"] = 0.0158537,
            ["fuel"] = 1.0,
            ["turretWeapons"] = new List<object>(),
            ["turretMagazines"] = new List<object>(),
            ["pylonLoadout"] = new List<object>(),
            ["logistics"] = new List<object>
            {
                -1.0,
                -1.0,
                -1.0
            },
            ["attached"] = new List<object>(),
            ["rackChannels"] = new List<object>(),
            ["aceCargo"] = new List<object>
            {
                new List<object>
                {
                    "uksf_resupply_g14",
                    new List<object>(),
                    new List<object>(),
                    ""
                },
                new List<object>
                {
                    "uksf_resupply_g14",
                    new List<object>(),
                    new List<object>(),
                    ""
                },
                new List<object>
                {
                    "uksf_resupply_g14",
                    new List<object>(),
                    new List<object>(),
                    ""
                }
            },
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

        var raw = BuildMinimalSessionHashmap();
        raw["objects"] = new List<object> { realObject };
        raw["dateTime"] = new List<object>
        {
            2038L,
            6L,
            20L,
            2L,
            44L
        };

        var session = PersistenceConverter.FromHashmap(raw);

        session.Objects.Should().HaveCount(1);
        var obj = session.Objects[0];
        obj.Id.Should().Be("uksf_resupply_r4_728144_65204");
        obj.Type.Should().Be("uksf_resupply_r4");
        obj.Position.Should().BeEquivalentTo(new[] { 11614.5, 3722.82, 20.8851 });
        obj.Damage.Should().BeApproximately(0.0158537, 0.0001);
        obj.Fuel.Should().Be(1.0);
        obj.AceCargo.Should().HaveCount(3);
        obj.AceCargo[0].ClassName.Should().Be("uksf_resupply_g14");
        obj.AceCargo[1].ClassName.Should().Be("uksf_resupply_g14");
        obj.AceCargo[2].ClassName.Should().Be("uksf_resupply_g14");
        obj.Logistics.Should().BeEquivalentTo(new[] { -1.0, -1.0, -1.0 });
        obj.AceFortify.IsAceFortification.Should().BeFalse();
        obj.AceFortify.Side.Should().Be("WEST");

        var rawRoundTripped = PersistenceConverter.ToHashmap(session);
        var sessionRoundTripped = PersistenceConverter.FromHashmap(rawRoundTripped);

        var objRt = sessionRoundTripped.Objects[0];
        objRt.Id.Should().Be(obj.Id);
        objRt.Type.Should().Be(obj.Type);
        objRt.Position.Should().BeEquivalentTo(obj.Position);
        objRt.Damage.Should().BeApproximately(obj.Damage, 0.0001);
        objRt.Fuel.Should().Be(obj.Fuel);
        objRt.AceCargo.Should().HaveCount(3);
        objRt.AceCargo[0].ClassName.Should().Be("uksf_resupply_g14");
        objRt.Logistics.Should().BeEquivalentTo(obj.Logistics);
    }
}
