using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public partial class PersistencePlayerConverterTests
{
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
            ["aceMedical"] = new Dictionary<string, object>(),
            ["earplugs"] = false,
            ["attachedItems"] = new List<object>(),
            ["radios"] = new List<object>(),
            ["diveState"] = new List<object> { false }
        };

    [Fact]
    public void FromHashmap_WithBasicPlayer_ShouldConvertAllFields()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["position"] = new List<object>
        {
            100.0,
            200.0,
            30.0
        };
        hashmap["vehicleState"] = new List<object>
        {
            "",
            "",
            -1L
        };
        hashmap["direction"] = 45.0;
        hashmap["animation"] = "amovpercmstpsnonwnondnon";
        hashmap["loadout"] = new List<object>
        {
            new List<object>
            {
                "arifle_MX_F",
                "",
                "",
                "",
                new List<object> { "30Rnd_65x39_caseless_mag", 30L },
                new List<object>(),
                ""
            },
            new List<object>(),
            new List<object>(),
            new List<object> { "U_B_CombatUniform_mcam", new List<object> { new List<object> { "FirstAidKit", 1L } } },
            new List<object>(),
            new List<object>(),
            "H_HelmetB",
            "",
            new List<object>(),
            new List<object>
            {
                "ItemMap",
                "ItemGPS",
                "ItemRadio",
                "ItemCompass",
                "ItemWatch",
                "NVGoggles"
            }
        };
        hashmap["damage"] = 0.25;
        hashmap["aceMedical"] = new Dictionary<string, object> { ["ace_medical_bloodVolume"] = 6.0, ["ace_medical_heartRate"] = 80L };
        hashmap["earplugs"] = true;
        hashmap["attachedItems"] = new List<object> { "ACE_IR_Strobe_Item" };
        hashmap["radios"] = new List<object>
        {
            new List<object>
            {
                "ACRE_PRC152",
                1L,
                0.8,
                "CENTER",
                0L
            }
        };
        hashmap["diveState"] = new List<object> { false };

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        result.Position.Should().BeEquivalentTo(new[] { 100.0, 200.0, 30.0 });
        result.VehicleState.VehicleId.Should().BeEmpty();
        result.VehicleState.Role.Should().BeEmpty();
        result.VehicleState.Index.Should().Be(-1);
        result.Direction.Should().Be(45.0);
        result.Animation.Should().Be("amovpercmstpsnonwnondnon");
        result.Loadout.PrimaryWeapon.Weapon.Should().Be("arifle_MX_F");
        result.Loadout.PrimaryWeapon.PrimaryMagazine.ClassName.Should().Be("30Rnd_65x39_caseless_mag");
        result.Loadout.PrimaryWeapon.PrimaryMagazine.Ammo.Should().Be(30);
        result.Loadout.Uniform.ClassName.Should().Be("U_B_CombatUniform_mcam");
        result.Loadout.Uniform.Items.Should().HaveCount(1);
        result.Loadout.Uniform.Items[0].ClassName.Should().Be("FirstAidKit");
        result.Loadout.Uniform.Items[0].Count.Should().Be(1);
        result.Loadout.Headgear.Should().Be("H_HelmetB");
        result.Loadout.LinkedItems.Map.Should().Be("ItemMap");
        result.Loadout.LinkedItems.Gps.Should().Be("ItemGPS");
        result.Loadout.LinkedItems.Radio.Should().Be("ItemRadio");
        result.Loadout.LinkedItems.Compass.Should().Be("ItemCompass");
        result.Loadout.LinkedItems.Watch.Should().Be("ItemWatch");
        result.Loadout.LinkedItems.Nvg.Should().Be("NVGoggles");
        result.Damage.Should().Be(0.25);
        result.AceMedical.BloodVolume.Should().Be(6.0);
        result.AceMedical.HeartRate.Should().Be(80);
        result.Earplugs.Should().BeTrue();
        result.AttachedItems.Should().BeEquivalentTo(new[] { "ACE_IR_Strobe_Item" });
        result.Radios.Should().HaveCount(1);
        result.Radios[0].Type.Should().Be("ACRE_PRC152");
        result.Radios[0].Channel.Should().Be(1);
        result.Radios[0].Volume.Should().Be(0.8);
        result.Radios[0].Spatial.Should().Be("CENTER");
        result.Radios[0].PttIndex.Should().Be(0);
        result.DiveState.IsDiving.Should().BeFalse();
        result.DiveState.RawData.Should().BeEmpty();
    }

    [Fact]
    public void FromHashmap_WithTurretVehicleState_ShouldHandleIntArrayIndex()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["vehicleState"] = new List<object>
        {
            "veh_123",
            "turret",
            new List<object> { 0L, 1L }
        };

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        result.VehicleState.VehicleId.Should().Be("veh_123");
        result.VehicleState.Role.Should().Be("turret");
        result.VehicleState.Index.Should().BeEquivalentTo(new[] { 0, 1 });
    }

    [Fact]
    public void FromHashmap_WithCargoVehicleState_ShouldHandleIntIndex()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["vehicleState"] = new List<object>
        {
            "veh_456",
            "cargo",
            3L
        };

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        result.VehicleState.VehicleId.Should().Be("veh_456");
        result.VehicleState.Role.Should().Be("cargo");
        result.VehicleState.Index.Should().Be(3);
    }

    [Fact]
    public void FromHashmap_WithDiveState33Elements_ShouldCaptureFullState()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        var diveState = new List<object> { true };
        for (var i = 1; i <= 32; i++)
        {
            diveState.Add((double)i * 0.5);
        }

        hashmap["diveState"] = diveState;

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        result.DiveState.IsDiving.Should().BeTrue();
        result.DiveState.RawData.Should().HaveCount(32);
        result.DiveState.RawData[0].Should().Be(0.5);
        result.DiveState.RawData[31].Should().Be(16.0);
    }

    [Fact]
    public void FromHashmap_WithEmptyWeaponSlots_ShouldNotError()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["loadout"] = new List<object>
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
        };

        var act = () => PersistencePlayerConverter.FromHashmap(hashmap);

        act.Should().NotThrow();
        var result = PersistencePlayerConverter.FromHashmap(hashmap);
        result.Loadout.PrimaryWeapon.Weapon.Should().BeEmpty();
        result.Loadout.SecondaryWeapon.Weapon.Should().BeEmpty();
        result.Loadout.Handgun.Weapon.Should().BeEmpty();
    }
}
