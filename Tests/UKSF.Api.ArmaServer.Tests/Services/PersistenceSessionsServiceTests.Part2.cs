using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Parsing;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class PersistenceSessionsServiceTests
{
    [Fact]
    public void RoundTrip_ObjectWithEmptyCollections_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "empty-collections",
            Type = "B_Truck_01_transport_F",
            Position = [],
            VectorDirUp = [],
            TurretWeapons = [],
            TurretMagazines = [],
            PylonLoadout = [],
            Logistics = [],
            Attached = [],
            RackChannels = [],
            AceCargo = [],
            Inventory = new InventoryContainer(),
            AceFortify = new AceFortifyState(),
            AceMedical = new ObjectMedicalState(),
            AceRepair = new ObjectRepairState()
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Id.Should().Be("empty-collections");
        deserialized.Position.Should().BeEmpty();
        deserialized.VectorDirUp.Should().BeEmpty();
        deserialized.TurretWeapons.Should().BeEmpty();
        deserialized.TurretMagazines.Should().BeEmpty();
        deserialized.PylonLoadout.Should().BeEmpty();
        deserialized.Logistics.Should().BeEmpty();
        deserialized.Attached.Should().BeEmpty();
        deserialized.RackChannels.Should().BeEmpty();
        deserialized.AceCargo.Should().BeEmpty();
    }

    [Fact]
    public void RoundTrip_ObjectWithNestedAceCargo_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "nested-cargo",
            Type = "B_CargoNet_01_ammo_F",
            AceCargo =
            [
                new AceCargoEntry
                {
                    ClassName = "Box_IND_Ammo_F",
                    Cargo = [new AceCargoEntry { ClassName = "nested_item_1" }],
                    CustomName = "Ammo Box"
                }
            ]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.AceCargo.Should().HaveCount(1);
        deserialized.AceCargo[0].ClassName.Should().Be("Box_IND_Ammo_F");
        deserialized.AceCargo[0].Cargo.Should().HaveCount(1);
        deserialized.AceCargo[0].Cargo[0].ClassName.Should().Be("nested_item_1");
        deserialized.AceCargo[0].CustomName.Should().Be("Ammo Box");
    }

    [Fact]
    public void RoundTrip_ObjectWithTurretWeapons_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "turret-weapons",
            Type = "B_APC_Tracked_01_AA_F",
            TurretWeapons =
            [
                new TurretWeaponsEntry { TurretPath = [0, 1], Weapons = ["weapon1", "weapon2"] }
            ]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.TurretWeapons.Should().HaveCount(1);
        deserialized.TurretWeapons[0].TurretPath.Should().BeEquivalentTo(new[] { 0, 1 });
        deserialized.TurretWeapons[0].Weapons.Should().BeEquivalentTo(new[] { "weapon1", "weapon2" });
    }

    [Fact]
    public void RoundTrip_ObjectWithPylonLoadout_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "pylon-loadout",
            Type = "B_Plane_CAS_01_dynamicLoadout_F",
            PylonLoadout =
            [
                new PylonEntry { Magazine = "mag1", Ammo = 20 },
                new PylonEntry { Magazine = "mag2", Ammo = 0 }
            ]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.PylonLoadout.Should().HaveCount(2);
        deserialized.PylonLoadout[0].Magazine.Should().Be("mag1");
        deserialized.PylonLoadout[0].Ammo.Should().Be(20);
        deserialized.PylonLoadout[1].Magazine.Should().Be("mag2");
        deserialized.PylonLoadout[1].Ammo.Should().Be(0);
    }

    [Fact]
    public void RoundTrip_ObjectWithAttachedObjects_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "attached-objects",
            Type = "B_MRAP_01_F",
            Attached =
            [
                new AttachedObject { ClassName = "classname", Offset = [0.1, 0.2, 0.3] }
            ]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Attached.Should().HaveCount(1);
        deserialized.Attached[0].ClassName.Should().Be("classname");
        deserialized.Attached[0].Offset.Should().BeEquivalentTo(new[] { 0.1, 0.2, 0.3 });
    }

    [Fact]
    public void RoundTrip_ObjectWithSpecialLogistics_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "special-logistics",
            Type = "B_Truck_01_ammo_F",
            Logistics = [0.0, -1.0, 999999.99, 42.0]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Logistics.Should().BeEquivalentTo(original.Logistics);
    }

    [Fact]
    public void RoundTrip_PlayerWithAllFields_PreservesData()
    {
        var original = new PlayerRedeployData
        {
            Position = [1000.0, 2000.0, 5.5],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = "persistence_id_123",
                Role = "driver",
                Index = -1
            },
            Direction = 270.0,
            Animation = "AmovPercMstpSlowWrflDnon",
            Loadout =
                new ArmaLoadout
                {
                    PrimaryWeapon = new WeaponSlot { Weapon = "arifle_MX_F" }, Uniform = new ContainerSlot { ClassName = "U_B_CombatUniform_mcam" }
                },
            Damage = 0.15,
            AceMedical = new AceMedicalState
            {
                BloodVolume = 5.5,
                HeartRate = 90.0,
                InPain = true
            },
            Earplugs = true,
            AttachedItems = ["NVGoggles", "ItemMap", "ItemCompass"],
            Radios =
            [
                new RadioState
                {
                    Type = "ACRE_PRC152",
                    Channel = 1,
                    Volume = 1.0,
                    Spatial = "CENTER"
                }
            ],
            DiveState = new PlayerDiveState { IsDiving = false }
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PlayerRedeployData>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Position.Should().BeEquivalentTo(original.Position);
        deserialized.Direction.Should().Be(original.Direction);
        deserialized.Animation.Should().Be(original.Animation);
        deserialized.Damage.Should().Be(original.Damage);
        deserialized.Earplugs.Should().Be(original.Earplugs);
        deserialized.AttachedItems.Should().BeEquivalentTo(original.AttachedItems);

        deserialized.VehicleState.VehicleId.Should().Be("persistence_id_123");
        deserialized.VehicleState.Role.Should().Be("driver");
        ((JsonElement)deserialized.VehicleState.Index).GetInt32().Should().Be(-1);

        deserialized.Loadout.PrimaryWeapon.Weapon.Should().Be("arifle_MX_F");
        deserialized.Loadout.Uniform.ClassName.Should().Be("U_B_CombatUniform_mcam");

        deserialized.AceMedical.BloodVolume.Should().Be(original.AceMedical.BloodVolume);
        deserialized.AceMedical.HeartRate.Should().Be(original.AceMedical.HeartRate);
        deserialized.AceMedical.InPain.Should().Be(original.AceMedical.InPain);

        deserialized.Radios.Should().HaveCount(1);
        deserialized.Radios[0].Type.Should().Be("ACRE_PRC152");
        deserialized.Radios[0].Channel.Should().Be(1);

        deserialized.DiveState.IsDiving.Should().BeFalse();
    }

    [Fact]
    public void RoundTrip_PlayerOnFoot_PreservesData()
    {
        var original = new PlayerRedeployData
        {
            Position = [500.0, 600.0, 0.0],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = string.Empty,
                Role = string.Empty,
                Index = -1
            },
            Direction = 90.0,
            Animation = "AmovPercMstpSnonWnonDnon"
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PlayerRedeployData>(json);

        deserialized.Should().NotBeNull();
        deserialized!.VehicleState.VehicleId.Should().Be(string.Empty);
        deserialized.VehicleState.Role.Should().Be(string.Empty);
        ((JsonElement)deserialized.VehicleState.Index).GetInt32().Should().Be(-1);
    }
}
