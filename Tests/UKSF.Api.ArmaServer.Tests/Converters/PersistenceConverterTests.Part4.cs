using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public partial class PersistenceConverterTests
{
    [Fact]
    public void FullRoundTrip_HashmapToSessionAndBack_ShouldBeConsistent()
    {
        var supplyCrate = new Dictionary<string, object>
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

        var vehicle = new Dictionary<string, object>
        {
            ["id"] = "UK3CB_BAF_LandRover_Hard_FFR_Sand_A_662960_75545",
            ["type"] = "UK3CB_BAF_LandRover_Hard_FFR_Sand_A",
            ["position"] = new List<object>
            {
                11486.1,
                2392.07,
                23.017
            },
            ["vectorDirUp"] = new List<object>
            {
                new List<object>
                {
                    -0.812788,
                    -0.582542,
                    -0.00454635
                },
                new List<object>
                {
                    -0.00650863,
                    0.00127696,
                    0.999978
                }
            },
            ["damage"] = 0.0,
            ["fuel"] = 0.998611,
            ["turretWeapons"] = new List<object> { new List<object> { new List<object> { 0L }, new List<object> { "UK3CB_BAF_L7A2" } } },
            ["turretMagazines"] = new List<object>
            {
                new List<object>
                {
                    "UK3CB_BAF_200Rnd_762_T",
                    new List<object> { 0L },
                    200L,
                    1234L,
                    5678L
                }
            },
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
                    "ACE_Wheel",
                    new List<object>(),
                    new List<object>(),
                    ""
                },
                new List<object>
                {
                    "ACE_Wheel",
                    new List<object>(),
                    new List<object>(),
                    ""
                }
            },
            ["inventory"] = new List<object>
            {
                new List<object> { new List<object>(), new List<object>() },
                new List<object> { new List<object>(), new List<object>() },
                new List<object> { new List<object> { "FirstAidKit" }, new List<object> { 4L } },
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

        var playerHashmap = new Dictionary<string, object>
        {
            ["position"] = new List<object>
            {
                11500.0,
                2400.0,
                25.0
            },
            ["vehicleState"] = new List<object>
            {
                "",
                "",
                -1L
            },
            ["direction"] = 135.5,
            ["animation"] = "amovpercmstpsnonwnondnon",
            ["loadout"] = new List<object>
            {
                new List<object>
                {
                    "arifle_MX_F",
                    "",
                    "",
                    "optic_Aco",
                    new List<object> { "30Rnd_65x39_caseless_mag", 30L },
                    new List<object>(),
                    ""
                },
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
                    "ItemMap",
                    "ItemGPS",
                    "ItemRadio",
                    "ItemCompass",
                    "ItemWatch",
                    ""
                }
            },
            ["damage"] = 0.15,
            ["aceMedical"] = "{}",
            ["earplugs"] = false,
            ["attachedItems"] = new List<object>(),
            ["radios"] = new List<object>(),
            ["diveState"] = new List<object> { false }
        };

        var marker = new List<object>
        {
            "fob_alpha",
            new List<object> { 11500.0, 2400.0 },
            "RECTANGLE",
            "hd_dot",
            "Solid",
            new List<object> { 50.0, 50.0 },
            "ColorRed",
            1.0,
            0.0,
            "FOB Alpha"
        };

        var raw = new Dictionary<string, object>
        {
            { "objects", new List<object> { supplyCrate, vehicle } },
            { "deletedObjects", new List<object> { "deleted_obj_1" } },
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
            { "mapMarkers", new List<object> { marker } },
            { "players", new Dictionary<string, object> { { "76561198068932442", playerHashmap } } },
            {
                "uksf_safehouses_state", new List<object>
                {
                    new List<object>(),
                    new List<object>(),
                    new List<object>()
                }
            }
        };

        var session1 = PersistenceConverter.FromHashmap(raw);
        var rawRoundTripped = PersistenceConverter.ToHashmap(session1);
        var session2 = PersistenceConverter.FromHashmap(rawRoundTripped);

        session2.Objects.Should().HaveCount(session1.Objects.Count);
        session2.Players.Should().HaveCount(session1.Players.Count);
        session2.ArmaDateTime.Should().BeEquivalentTo(session1.ArmaDateTime);
        session2.Markers.Should().HaveCount(session1.Markers.Count);
        session2.DeletedObjects.Should().BeEquivalentTo(session1.DeletedObjects);
        session2.CustomData.Should().HaveCount(session1.CustomData.Count);

        session2.Objects[0].Id.Should().Be("uksf_resupply_r4_728144_65204");
        session2.Objects[0].AceCargo.Should().HaveCount(3);
        session2.Objects[1].Id.Should().Be("UK3CB_BAF_LandRover_Hard_FFR_Sand_A_662960_75545");
        session2.Objects[1].TurretWeapons.Should().HaveCount(1);
        session2.Objects[1].TurretMagazines.Should().HaveCount(1);

        session2.Players.Should().ContainKey("76561198068932442");
        var player = session2.Players["76561198068932442"];
        player.Position.Should().BeEquivalentTo(new[] { 11500.0, 2400.0, 25.0 });
        player.Direction.Should().Be(135.5);
        player.Animation.Should().Be("amovpercmstpsnonwnondnon");
        player.Loadout.PrimaryWeapon.Weapon.Should().Be("arifle_MX_F");
        player.Damage.Should().BeApproximately(0.15, 0.001);
    }
}
