using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public partial class PersistenceConverterTests
{
    [Fact]
    public void FromHashmap_WithRealVehicleData_ShouldHandleTurrets()
    {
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

        var raw = BuildMinimalSessionHashmap();
        raw["objects"] = new List<object> { vehicle };

        var session = PersistenceConverter.FromHashmap(raw);

        session.Objects.Should().HaveCount(1);
        var obj = session.Objects[0];

        obj.Id.Should().Be("UK3CB_BAF_LandRover_Hard_FFR_Sand_A_662960_75545");
        obj.Type.Should().Be("UK3CB_BAF_LandRover_Hard_FFR_Sand_A");
        obj.Fuel.Should().BeApproximately(0.998611, 0.0001);

        obj.TurretWeapons.Should().HaveCount(1);
        obj.TurretWeapons[0].TurretPath.Should().BeEquivalentTo(new[] { 0 });
        obj.TurretWeapons[0].Weapons.Should().BeEquivalentTo(new[] { "UK3CB_BAF_L7A2" });

        obj.TurretMagazines.Should().HaveCount(1);
        obj.TurretMagazines[0].ClassName.Should().Be("UK3CB_BAF_200Rnd_762_T");
        obj.TurretMagazines[0].TurretPath.Should().BeEquivalentTo(new[] { 0 });
        obj.TurretMagazines[0].AmmoCount.Should().Be(200);

        obj.Inventory.Items.ClassNames.Should().BeEquivalentTo(new[] { "FirstAidKit" });
        obj.Inventory.Items.Counts.Should().BeEquivalentTo(new[] { 4 });

        obj.AceCargo.Should().HaveCount(2);
        obj.AceCargo[0].ClassName.Should().Be("ACE_Wheel");
        obj.AceCargo[1].ClassName.Should().Be("ACE_Wheel");
    }
}
