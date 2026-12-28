using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.Models.Persistence;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Converters;

public class PersistenceObjectSavedContentsTests
{
    public PersistenceObjectSavedContentsTests()
    {
        PersistenceBsonClassMaps.Register();
    }

    [Fact]
    public void Inventory_contents_survive_the_database()
    {
        var inventory = Inventory(Contents());

        var result = SaveAndLoad(Saved(inventory));

        result["inventory"].Should().BeEquivalentTo(inventory, options => options.WithStrictOrdering());
    }

    [Fact]
    public void Contents_of_ace_cargo_survive_the_database()
    {
        var inventory = Inventory(Contents());
        var raw = Saved(Inventory());
        raw["aceCargo"] = List(List("Box_NATO_Equip_F", List(), inventory, "Spares"));

        var result = SaveAndLoad(raw);

        var cargo = ((List<object>)result["aceCargo"]).Single().Should().BeOfType<List<object>>().Subject;
        cargo[2].Should().BeEquivalentTo(inventory, options => options.WithStrictOrdering());
    }

    [Fact]
    public void Ace_cargo_keeps_its_persistence_id_only_when_it_has_one()
    {
        var cargo = List(List("Box_NATO_Equip_F", List(), Inventory(), "", "crate_002"), List("ACE_Wheel", List(), Inventory(), ""));
        var raw = Saved(Inventory());
        raw["aceCargo"] = cargo;

        var result = SaveAndLoad(raw);

        result["aceCargo"].Should().BeEquivalentTo(cargo, options => options.WithStrictOrdering());
    }

    [Fact]
    public void Hit_point_damage_survives_the_database()
    {
        var raw = Saved(Inventory());
        raw["hitPoints"] = List(0L, 0.8, 1L);

        var result = SaveAndLoad(raw);

        result["hitPoints"].Should().BeEquivalentTo(new[] { 0.0, 0.8, 1.0 }, options => options.WithStrictOrdering());
    }

    [Fact]
    public void An_object_stored_before_the_new_fields_loads_with_none()
    {
        var stored = PersistenceObjectConverter.FromHashmap(Saved(Inventory())).ToBsonDocument();
        stored.Remove("hitPoints");
        stored["inventory"].AsBsonDocument.Remove("contents");

        stored.Names.Should().NotContain("hitPoints");
        stored["inventory"].AsBsonDocument.Names.Should().NotContain("contents");
        var result = PersistenceObjectConverter.ToHashmap(BsonSerializer.Deserialize<PersistenceObject>(stored));

        ((List<object>)result["hitPoints"]).Should().BeEmpty();
        result["inventory"].Should().BeEquivalentTo(Inventory(), options => options.WithStrictOrdering());
    }

    private static Dictionary<string, object> SaveAndLoad(Dictionary<string, object> raw)
    {
        var stored = PersistenceObjectConverter.FromHashmap(raw).ToBsonDocument();
        return PersistenceObjectConverter.ToHashmap(BsonSerializer.Deserialize<PersistenceObject>(stored));
    }

    private static Dictionary<string, object> Saved(List<object> inventory) =>
        new()
        {
            ["id"] = "crate_001",
            ["type"] = "Box_NATO_Equip_F",
            ["inventory"] = inventory
        };

    private static List<object> Inventory(List<object> contents = null)
    {
        var inventory = List(List(List("arifle_MX_F"), List(2)), List(List(), List()), List(List("V_PlateCarrier1_rgr"), List(1)), List(List(), List()));
        if (contents is not null)
        {
            inventory.Add(contents);
        }

        return inventory;
    }

    private static List<object> Contents()
    {
        var weapon = List("arifle_MX_F", "muzzle_snds_H", "", "optic_Aco", List("30Rnd_65x39_caseless_mag", 12L), List(), "");
        var vest = List(List(), List(List(1L, "16Rnd_9x21_Mag", 5L)), List(List(1L, "ACE_morphine")), List());
        return List(
            List(List(2L, weapon)),
            List(List(1L, "30Rnd_65x39_caseless_mag", 7L)),
            List(List(4L, "ACE_fieldDressing")),
            List(List(1L, "V_PlateCarrier1_rgr", vest))
        );
    }

    private static List<object> List(params object[] values) => [..values];
}
