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
    public void FromHashmap_WithContainerItemTypes_ShouldConvertAllFourTypes()
    {
        var hashmap = BuildMinimalPlayerHashmap();

        var weaponInContainer = new List<object>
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
            1L
        };

        hashmap["loadout"] = new List<object>
        {
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object>
            {
                "U_B_CombatUniform_mcam",
                new List<object>
                {
                    new List<object> { "FirstAidKit", 1L },
                    new List<object>
                    {
                        "30Rnd_65x39_caseless_mag",
                        2L,
                        30L
                    },
                    weaponInContainer,
                    new List<object> { "B_Carryall_khk", true }
                }
            },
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

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        var items = result.Loadout.Uniform.Items;
        items.Should().HaveCount(4);

        items[0].Type.Should().Be("item");
        items[0].ClassName.Should().Be("FirstAidKit");
        items[0].Count.Should().Be(1);
        items[0].Ammo.Should().BeNull();
        items[0].Weapon.Should().BeNull();
        items[0].IsBackpack.Should().BeNull();

        items[1].Type.Should().Be("magazine");
        items[1].ClassName.Should().Be("30Rnd_65x39_caseless_mag");
        items[1].Count.Should().Be(2);
        items[1].Ammo.Should().Be(30);

        items[2].Type.Should().Be("weapon");
        items[2].Weapon.Should().NotBeNull();
        items[2].Weapon!.Weapon.Should().Be("arifle_MX_F");
        items[2].Count.Should().Be(1);

        items[3].Type.Should().Be("container");
        items[3].ClassName.Should().Be("B_Carryall_khk");
        items[3].IsBackpack.Should().BeTrue();
    }

    [Fact]
    public void FromHashmap_WithStowedWeaponAsObjectArray_ShouldStillBeWeaponType()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["loadout"] = new List<object>
        {
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object>
            {
                "STKR_PackCom",
                new object[]
                {
                    new object[] { new object[] { "arifle_MX_F", "", "", "", new object[] { "30Rnd_65x39_caseless_mag", 30L }, new object[] { }, "" }, 1L }
                }
            },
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

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        var items = result.Loadout.Backpack.Items;
        items.Should().HaveCount(1);
        items[0].Type.Should().Be("weapon");
        items[0].Weapon.Should().NotBeNull();
        items[0].Weapon!.Weapon.Should().Be("arifle_MX_F");
        items[0].ClassName.Should().NotBe("System.Object[]");
    }

    [Fact]
    public void FromHashmap_WithUnknownContainerItemShape_ShouldThrow()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["loadout"] = new List<object>
        {
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object>(),
            new List<object> { "STKR_PackCom", new List<object> { new List<object> { 42L, 1L } } },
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
        act.Should().Throw<FormatException>().WithMessage("Unknown container item shape*");
    }

    [Fact]
    public void FromHashmap_WithAceMedicalDictionary_PopulatedWounds_ArrayInner()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["aceMedical"] = new Dictionary<string, object>
        {
            ["ace_medical_bloodVolume"] = 5.5,
            ["ace_medical_openWounds"] = new Dictionary<string, object> { ["Head"] = new object[] { new object[] { 15L, 1L, 0.1, 0.5 } } }
        };

        var result = PersistencePlayerConverter.FromHashmap(hashmap);

        result.AceMedical.OpenWounds.Should().ContainKey("Head");
        result.AceMedical.OpenWounds["Head"].Should().HaveCount(1);
        result.AceMedical.OpenWounds["Head"][0].ClassComplex.Should().Be(15);
        result.AceMedical.OpenWounds["Head"][0].AmountOf.Should().Be(1);
        result.AceMedical.OpenWounds["Head"][0].BleedingRate.Should().BeApproximately(0.1, 0.0001);
        result.AceMedical.OpenWounds["Head"][0].WoundDamage.Should().BeApproximately(0.5, 0.0001);
    }

    [Fact]
    public void FromHashmap_WithPartiallyBandagedWound_FractionalAmountOf_ShouldParse()
    {
        var hashmap = BuildMinimalPlayerHashmap();
        hashmap["aceMedical"] = new Dictionary<string, object>
        {
            ["ace_medical_openWounds"] = new Dictionary<string, object>
            {
                ["leftleg"] = new object[] { new object[] { 20L, 1L, 0.0, 0.04 }, new object[] { 31L, 0.3, 0.015287, 0.492462 } }
            }
        };

        var act = () => PersistencePlayerConverter.FromHashmap(hashmap);

        var result = act.Should().NotThrow().Subject;
        result.AceMedical.OpenWounds["leftleg"].Should().HaveCount(2);
        result.AceMedical.OpenWounds["leftleg"][1].ClassComplex.Should().Be(31);
        result.AceMedical.OpenWounds["leftleg"][1].AmountOf.Should().BeApproximately(0.3, 0.0001);
        result.AceMedical.OpenWounds["leftleg"][1].WoundDamage.Should().BeApproximately(0.492462, 0.0001);
    }
}
