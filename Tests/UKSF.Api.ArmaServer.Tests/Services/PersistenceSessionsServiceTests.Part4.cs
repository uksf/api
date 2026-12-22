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
    public void RoundTrip_AceMedical_WithUnknownFields_PreservesAdditionalData()
    {
        var json = """
                   {
                       "ace_medical_bloodvolume": 5.5,
                       "ace_medical_heartrate": 90,
                       "ace_medical_bloodpressure": [70, 110],
                       "ace_medical_future_field": [1, 2, 3],
                       "ace_medical_another_new_thing": "test"
                   }
                   """;

        var state = JsonSerializer.Deserialize<AceMedicalState>(json);

        state.Should().NotBeNull();
        state!.BloodVolume.Should().Be(5.5);
        state.HeartRate.Should().Be(90);
        state.BloodPressure.Should().BeEquivalentTo(new[] { 70.0, 110.0 });
        state.AdditionalData.Should().ContainKey("ace_medical_future_field");
        state.AdditionalData.Should().ContainKey("ace_medical_another_new_thing");

        var reserialized = JsonSerializer.Serialize(state);
        reserialized.Should().Contain("ace_medical_future_field");
        reserialized.Should().Contain("ace_medical_another_new_thing");
    }

    [Fact]
    public void RoundTrip_AceMedicalState_WithWounds_PreservesData()
    {
        var original = new AceMedicalState
        {
            BloodVolume = 5.5,
            OpenWounds = new Dictionary<string, List<WoundEntry>>
            {
                ["0"] =
                [
                    new WoundEntry
                    {
                        ClassComplex = 1,
                        AmountOf = 2,
                        BleedingRate = 0.1,
                        WoundDamage = 0.5
                    }
                ]
            },
            Medications =
            [
                new MedicationEntry
                {
                    Medication = "Morphine",
                    TimeOffset = 0.0,
                    HrAdjust = -20.0
                }
            ],
            IvBags =
            [
                new IvBagEntry
                {
                    Volume = 500.0,
                    Type = "Saline",
                    PartIndex = 0
                }
            ],
            TriageCard =
            [
                new TriageCardEntry
                {
                    Item = "ace_triage_green",
                    Count = 1,
                    Timestamp = 100.0
                }
            ],
            Logs = [new MedicalLogCategory { LogType = "treatment", Entries = [new MedicalLogEntry { Message = "Applied bandage" }] }]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<AceMedicalState>(json);

        deserialized.Should().NotBeNull();
        deserialized!.BloodVolume.Should().Be(5.5);
        deserialized.OpenWounds.Should().ContainKey("0");
        deserialized.OpenWounds["0"].Should().HaveCount(1);
        deserialized.OpenWounds["0"][0].ClassComplex.Should().Be(1);
        deserialized.OpenWounds["0"][0].AmountOf.Should().Be(2);
        deserialized.Medications.Should().HaveCount(1);
        deserialized.Medications[0].Medication.Should().Be("Morphine");
        deserialized.IvBags.Should().HaveCount(1);
        deserialized.IvBags[0].Volume.Should().Be(500.0);
        deserialized.TriageCard.Should().HaveCount(1);
        deserialized.TriageCard[0].Item.Should().Be("ace_triage_green");
        deserialized.Logs.Should().HaveCount(1);
        deserialized.Logs[0].LogType.Should().Be("treatment");
    }

    [Fact]
    public void BsonDeserialize_LegacyWound_AmountOfStoredAsInt32_ReadsAsDouble()
    {
        var bson = new MongoDB.Bson.BsonDocument
        {
            { "classComplex", 31 },
            { "amountOf", 2 },
            { "bleedingRate", 0.015287 },
            { "woundDamage", 0.492462 }
        };

        var act = () => MongoDB.Bson.Serialization.BsonSerializer.Deserialize<WoundEntry>(bson);

        var wound = act.Should().NotThrow().Subject;
        wound.AmountOf.Should().Be(2);
    }

    [Fact]
    public void RoundTrip_ArmaLoadout_WithAllSlots_PreservesData()
    {
        var original = new ArmaLoadout
        {
            PrimaryWeapon = new WeaponSlot
            {
                Weapon = "arifle_MX_F",
                Optic = "optic_MRCO",
                PrimaryMagazine = new MagazineState { ClassName = "30Rnd_65x39_caseless_mag", Ammo = 25 }
            },
            Uniform = new ContainerSlot { ClassName = "U_B_CombatUniform_mcam", Items = [new ContainerItem { ClassName = "FirstAidKit", Count = 3 }] },
            Headgear = "H_HelmetB",
            LinkedItems = new LinkedItems { Map = "ItemMap", Compass = "ItemCompass" }
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<ArmaLoadout>(json);

        deserialized.Should().NotBeNull();
        deserialized!.PrimaryWeapon.Weapon.Should().Be("arifle_MX_F");
        deserialized.PrimaryWeapon.Optic.Should().Be("optic_MRCO");
        deserialized.PrimaryWeapon.PrimaryMagazine.ClassName.Should().Be("30Rnd_65x39_caseless_mag");
        deserialized.PrimaryWeapon.PrimaryMagazine.Ammo.Should().Be(25);
        deserialized.Uniform.ClassName.Should().Be("U_B_CombatUniform_mcam");
        deserialized.Uniform.Items.Should().HaveCount(1);
        deserialized.Uniform.Items[0].ClassName.Should().Be("FirstAidKit");
        deserialized.Uniform.Items[0].Count.Should().Be(3);
        deserialized.Headgear.Should().Be("H_HelmetB");
        deserialized.LinkedItems.Map.Should().Be("ItemMap");
        deserialized.LinkedItems.Compass.Should().Be("ItemCompass");
    }

    [Fact]
    public void RoundTrip_ContainerItem_AllTypes_PreservesData()
    {
        var original = new ContainerSlot
        {
            ClassName = "B_Carryall_ocamo",
            Items =
            [
                new ContainerItem
                {
                    Type = "item",
                    ClassName = "FirstAidKit",
                    Count = 1
                },
                new ContainerItem
                {
                    Type = "magazine",
                    ClassName = "30Rnd_65x39_caseless_mag",
                    Count = 2,
                    Ammo = 30
                },
                new ContainerItem
                {
                    Type = "weapon",
                    Weapon = new WeaponSlot
                    {
                        Weapon = "arifle_MX_ACO_pointer_F",
                        Pointer = "acc_pointer_IR",
                        Optic = "optic_Aco"
                    },
                    Count = 1
                },
                new ContainerItem
                {
                    Type = "container",
                    ClassName = "B_Carryall_khk",
                    IsBackpack = true
                }
            ]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<ContainerSlot>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Items.Should().HaveCount(4);

        deserialized.Items[0].Type.Should().Be("item");
        deserialized.Items[0].ClassName.Should().Be("FirstAidKit");
        deserialized.Items[0].Count.Should().Be(1);

        deserialized.Items[1].Type.Should().Be("magazine");
        deserialized.Items[1].ClassName.Should().Be("30Rnd_65x39_caseless_mag");
        deserialized.Items[1].Count.Should().Be(2);
        deserialized.Items[1].Ammo.Should().Be(30);

        deserialized.Items[2].Type.Should().Be("weapon");
        deserialized.Items[2].Weapon.Should().NotBeNull();
        deserialized.Items[2].Weapon!.Weapon.Should().Be("arifle_MX_ACO_pointer_F");
        deserialized.Items[2].Weapon.Pointer.Should().Be("acc_pointer_IR");
        deserialized.Items[2].Weapon.Optic.Should().Be("optic_Aco");
        deserialized.Items[2].Count.Should().Be(1);

        deserialized.Items[3].Type.Should().Be("container");
        deserialized.Items[3].ClassName.Should().Be("B_Carryall_khk");
        deserialized.Items[3].IsBackpack.Should().BeTrue();
    }

    [Fact]
    public void Deserialize_ContainerItem_WithoutTypeField_DefaultsToItem()
    {
        const string json = """{"className":"FirstAidKit","count":3}""";
        var deserialized = JsonSerializer.Deserialize<ContainerItem>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Type.Should().Be("item");
        deserialized.ClassName.Should().Be("FirstAidKit");
        deserialized.Count.Should().Be(3);
    }

    [Fact]
    public async Task HandleSaveAsync_WithHashmapFormat_SavesViaConverter()
    {
        const string rawJson = """
                               {
                                   "objects": [
                                       {"id":"obj-1","type":"B_MRAP_01_F","position":[100.5,200.3,0.1],"vectorDirUp":[[0,1,0],[0,0,1]],"damage":0.25,"fuel":0.8,"turretWeapons":[],"turretMagazines":[],"pylonLoadout":[],"logistics":[],"attached":[],"rackChannels":[],"aceCargo":[],"inventory":[[[],[]],[[],[]],[[],[]],[[],[]]],"aceFortify":[false,""],"aceMedical":[0,false,false],"aceRepair":[0,0],"customName":""}
                                   ],
                                   "dateTime": [2035,6,15,12,30],
                                   "deletedObjects": ["del-1"],
                                   "mapMarkers": [],
                                   "players": {}
                               }
                               """;

        DomainPersistenceSession savedSession = null;
        _mockContext.Setup(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), It.IsAny<string>()))
                    .Callback<DomainPersistenceSession, string>((s, _) => savedSession = s)
                    .ReturnsAsync(true);

        await _subject.HandleSaveAsync("raw-key", "session-1", JsonToDict(rawJson));

        savedSession.Should().NotBeNull();
        savedSession!.Key.Should().Be("raw-key");
        savedSession.Objects.Should().HaveCount(1);
        savedSession.Objects[0].Id.Should().Be("obj-1");
        savedSession.Objects[0].Type.Should().Be("B_MRAP_01_F");
        savedSession.Objects[0].Position.Should().BeEquivalentTo(new[] { 100.5, 200.3, 0.1 });
        savedSession.Objects[0].Damage.Should().Be(0.25);
        savedSession.Objects[0].Fuel.Should().Be(0.8);
        savedSession.DeletedObjects.Should().ContainSingle().Which.Should().Be("del-1");
        savedSession.ArmaDateTime.Should().BeEquivalentTo(new[] { 2035, 6, 15, 12, 30 });
    }
}
