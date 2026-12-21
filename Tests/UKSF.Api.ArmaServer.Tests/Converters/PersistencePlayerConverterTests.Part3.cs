using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public partial class PersistencePlayerConverterTests
{
    [Fact]
    public void ToHashmap_RoundTrip_ShouldPreserveAllFields()
    {
        var original = new PlayerRedeployData
        {
            Position = [150.0, 250.0, 5.0],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = "veh_rt",
                Role = "cargo",
                Index = 2
            },
            Direction = 90.0,
            Animation = "amovpercmstpsnonwnondnon",
            Loadout = new ArmaLoadout
            {
                PrimaryWeapon = new WeaponSlot
                {
                    Weapon = "arifle_MX_F",
                    Muzzle = "muzzle_snds_H",
                    PrimaryMagazine = new MagazineState { ClassName = "30Rnd_65x39_caseless_mag", Ammo = 25 }
                },
                Uniform = new ContainerSlot
                {
                    ClassName = "U_B_CombatUniform_mcam",
                    Items =
                    [
                        new ContainerItem
                        {
                            Type = "item",
                            ClassName = "FirstAidKit",
                            Count = 2
                        }
                    ]
                },
                Headgear = "H_HelmetB",
                LinkedItems = new LinkedItems
                {
                    Map = "ItemMap",
                    Gps = "ItemGPS",
                    Radio = "ItemRadio",
                    Compass = "ItemCompass",
                    Watch = "ItemWatch",
                    Nvg = "NVGoggles"
                }
            },
            Damage = 0.1,
            AceMedical = new AceMedicalState { BloodVolume = 6.0, HeartRate = 80 },
            Earplugs = true,
            AttachedItems = ["ACE_IR_Strobe_Item"],
            Radios =
            [
                new RadioState
                {
                    Type = "ACRE_PRC152",
                    Channel = 2,
                    Volume = 0.7,
                    Spatial = "LEFT",
                    PttIndex = 1
                }
            ],
            DiveState = new PlayerDiveState { IsDiving = false, RawData = [] }
        };

        var hashmap = PersistencePlayerConverter.ToHashmap(original);
        var roundTripped = PersistencePlayerConverter.FromHashmap(hashmap);

        roundTripped.Position.Should().BeEquivalentTo(original.Position);
        roundTripped.VehicleState.VehicleId.Should().Be(original.VehicleState.VehicleId);
        roundTripped.VehicleState.Role.Should().Be(original.VehicleState.Role);
        roundTripped.VehicleState.Index.Should().Be(original.VehicleState.Index);
        roundTripped.Direction.Should().Be(original.Direction);
        roundTripped.Animation.Should().Be(original.Animation);
        roundTripped.Loadout.PrimaryWeapon.Weapon.Should().Be(original.Loadout.PrimaryWeapon.Weapon);
        roundTripped.Loadout.PrimaryWeapon.Muzzle.Should().Be(original.Loadout.PrimaryWeapon.Muzzle);
        roundTripped.Loadout.PrimaryWeapon.PrimaryMagazine.ClassName.Should().Be(original.Loadout.PrimaryWeapon.PrimaryMagazine.ClassName);
        roundTripped.Loadout.PrimaryWeapon.PrimaryMagazine.Ammo.Should().Be(original.Loadout.PrimaryWeapon.PrimaryMagazine.Ammo);
        roundTripped.Loadout.Uniform.ClassName.Should().Be(original.Loadout.Uniform.ClassName);
        roundTripped.Loadout.Uniform.Items.Should().HaveCount(1);
        roundTripped.Loadout.Headgear.Should().Be(original.Loadout.Headgear);
        roundTripped.Loadout.LinkedItems.Map.Should().Be(original.Loadout.LinkedItems.Map);
        roundTripped.Loadout.LinkedItems.Nvg.Should().Be(original.Loadout.LinkedItems.Nvg);
        roundTripped.Damage.Should().Be(original.Damage);
        roundTripped.AceMedical.BloodVolume.Should().Be(original.AceMedical.BloodVolume);
        roundTripped.AceMedical.HeartRate.Should().Be(original.AceMedical.HeartRate);
        roundTripped.Earplugs.Should().Be(original.Earplugs);
        roundTripped.AttachedItems.Should().BeEquivalentTo(original.AttachedItems);
        roundTripped.Radios.Should().HaveCount(1);
        roundTripped.Radios[0].Type.Should().Be(original.Radios[0].Type);
        roundTripped.Radios[0].Channel.Should().Be(original.Radios[0].Channel);
        roundTripped.Radios[0].Volume.Should().Be(original.Radios[0].Volume);
        roundTripped.Radios[0].Spatial.Should().Be(original.Radios[0].Spatial);
        roundTripped.Radios[0].PttIndex.Should().Be(original.Radios[0].PttIndex);
        roundTripped.DiveState.IsDiving.Should().Be(original.DiveState.IsDiving);
    }

    [Fact]
    public void FromHashmap_WithAceMedicalDictionary_ShouldParseCorrectly()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["aceMedical"] = new Dictionary<string, object>
        {
            ["ace_medical_bloodVolume"] = 5.2,
            ["ace_medical_heartRate"] = 90L,
            ["ace_medical_openWounds"] = new Dictionary<string, object>(),
            ["ace_medical_pain"] = 0.3
        };

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        result.AceMedical.Should().NotBeNull();
        result.AceMedical.BloodVolume.Should().Be(5.2);
        result.AceMedical.HeartRate.Should().Be(90);
        result.AceMedical.Pain.Should().Be(0.3);
    }

    [Fact]
    public void ToHashmap_AceMedical_ShouldReturnDictionaryNotString()
    {
        var player = new PlayerRedeployData
        {
            Position = [0.0, 0.0, 0.0],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = "",
                Role = "",
                Index = -1
            },
            Direction = 0.0,
            Animation = "",
            Loadout = new ArmaLoadout(),
            Damage = 0.0,
            AceMedical = new AceMedicalState { BloodVolume = 6.0, HeartRate = 80 },
            Earplugs = false,
            AttachedItems = [],
            Radios = [],
            DiveState = new PlayerDiveState { IsDiving = false, RawData = [] }
        };

        var result = PersistencePlayerConverter.ToHashmap(player);

        result["aceMedical"].Should().BeOfType<Dictionary<string, object>>();
        var medical = (Dictionary<string, object>)result["aceMedical"];
        medical["ace_medical_bloodvolume"].Should().Be(6.0);
        medical["ace_medical_heartrate"].Should().Be(80.0);
    }

    [Fact]
    public void ToHashmap_ShouldProduceCorrectKeys()
    {
        var player = new PlayerRedeployData
        {
            Position = [0.0, 0.0, 0.0],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = "",
                Role = "",
                Index = -1
            },
            Direction = 0.0,
            Animation = "",
            Loadout = new ArmaLoadout(),
            Damage = 0.0,
            AceMedical = new AceMedicalState(),
            Earplugs = false,
            AttachedItems = [],
            Radios = [],
            DiveState = new PlayerDiveState { IsDiving = false, RawData = [] }
        };

        var result = PersistencePlayerConverter.ToHashmap(player);

        result.Should().HaveCount(11);
        result.Keys.Should()
              .BeEquivalentTo(
                  new[]
                  {
                      "position",
                      "vehicleState",
                      "direction",
                      "animation",
                      "loadout",
                      "damage",
                      "aceMedical",
                      "earplugs",
                      "attachedItems",
                      "radios",
                      "diveState"
                  }
              );
    }
}
