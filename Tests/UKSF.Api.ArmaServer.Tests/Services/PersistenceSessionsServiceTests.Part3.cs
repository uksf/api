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
    public void RoundTrip_PlayerInVehicle_PreservesData()
    {
        var original = new PlayerRedeployData
        {
            Position = [800.0, 900.0, 2.0],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = "persistence_id",
                Role = "driver",
                Index = -1
            },
            Direction = 45.0
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PlayerRedeployData>(json);

        deserialized.Should().NotBeNull();
        deserialized!.VehicleState.VehicleId.Should().Be("persistence_id");
        deserialized.VehicleState.Role.Should().Be("driver");
        ((JsonElement)deserialized.VehicleState.Index).GetInt32().Should().Be(-1);
    }

    [Fact]
    public void RoundTrip_PlayerInTurret_PreservesData()
    {
        var original = new PlayerRedeployData
        {
            Position = [800.0, 900.0, 2.0],
            VehicleState = new PlayerVehicleState
            {
                VehicleId = "persistence_id",
                Role = "turret",
                Index = 0
            },
            Direction = 180.0
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PlayerRedeployData>(json);

        deserialized.Should().NotBeNull();
        deserialized!.VehicleState.VehicleId.Should().Be("persistence_id");
        deserialized.VehicleState.Role.Should().Be("turret");
        ((JsonElement)deserialized.VehicleState.Index).GetInt32().Should().Be(0);
    }

    [Fact]
    public void RoundTrip_PlayerWithEmptyOptionalFields_PreservesData()
    {
        var original = new PlayerRedeployData();

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PlayerRedeployData>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Position.Should().BeEmpty();
        deserialized.VehicleState.Should().NotBeNull();
        deserialized.VehicleState.VehicleId.Should().Be(string.Empty);
        deserialized.Direction.Should().Be(0);
        deserialized.Animation.Should().Be(string.Empty);
        deserialized.Loadout.Should().NotBeNull();
        deserialized.Damage.Should().Be(0);
        deserialized.AceMedical.Should().NotBeNull();
        deserialized.AceMedical.BloodVolume.Should().Be(0);
        deserialized.Earplugs.Should().BeFalse();
        deserialized.AttachedItems.Should().BeEmpty();
        deserialized.Radios.Should().BeEmpty();
        deserialized.DiveState.Should().NotBeNull();
        deserialized.DiveState.IsDiving.Should().BeFalse();
    }

    [Fact]
    public void RoundTrip_PlayerWithRadios_PreservesData()
    {
        var original = new PlayerRedeployData
        {
            Radios =
            [
                new RadioState
                {
                    Type = "ACRE_PRC343",
                    Channel = 8,
                    Volume = 0.8,
                    Spatial = "CENTER",
                    PttIndex = 0
                }
            ]
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PlayerRedeployData>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Radios.Should().HaveCount(1);
        deserialized.Radios[0].Type.Should().Be("ACRE_PRC343");
        deserialized.Radios[0].Channel.Should().Be(8);
        deserialized.Radios[0].Volume.Should().Be(0.8);
        deserialized.Radios[0].Spatial.Should().Be("CENTER");
        deserialized.Radios[0].PttIndex.Should().Be(0);
    }

    [Fact]
    public void RoundTrip_TypedMarkers_PreservesData()
    {
        List<PersistenceMarker> markers =
        [
            new()
            {
                Name = "icon",
                Position = [1000, 2000, 0],
                Shape = "ICON",
                Type = "hd_dot",
                Brush = "Solid",
                Size = [1, 1],
                Colour = "ColorRed",
                Alpha = 1,
                Direction = 45,
                Text = "Target"
            },
            new()
            {
                Name = "line",
                Position = [0, 0, 0],
                Shape = "POLYLINE",
                Colour = "ColorBlue",
                Alpha = 0.8,
                Polyline = [100, 200, 300, 400]
            }
        ];

        var json = JsonSerializer.Serialize(new DomainPersistenceSession { Key = "markers", Markers = markers });

        JsonSerializer.Deserialize<DomainPersistenceSession>(json)!.Markers.Should().BeEquivalentTo(markers, o => o.WithStrictOrdering());
    }

    [Fact]
    public void RoundTrip_FullSession_PreservesData()
    {
        var original = new DomainPersistenceSession
        {
            Key = "full-session",
            Objects =
            [
                new PersistenceObject
                {
                    Id = "obj-1",
                    Type = "B_MRAP_01_F",
                    Position = [100.0, 200.0, 0.5],
                    VectorDirUp = [new[] { 1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0 }],
                    Damage = 0.1,
                    Fuel = 0.9
                },
                new PersistenceObject
                {
                    Id = "obj-2",
                    Type = "B_Heli_Light_01_F",
                    Position = [300.0, 400.0, 50.0],
                    Damage = 0.0,
                    Fuel = 1.0
                }
            ],
            DeletedObjects = ["deleted-obj-1", "deleted-obj-2"],
            Players = new Dictionary<string, PlayerRedeployData>
            {
                ["uid-1"] = new()
                {
                    Position = [500.0, 600.0, 0.0],
                    VehicleState = new PlayerVehicleState
                    {
                        VehicleId = "obj-1",
                        Role = "driver",
                        Index = -1
                    },
                    Direction = 90.0,
                    Animation = "AmovPercMstpSnonWnonDnon",
                    Earplugs = true,
                    AttachedItems = ["NVGoggles"]
                },
                ["uid-2"] = new()
                {
                    Position = [700.0, 800.0, 0.0],
                    VehicleState = new PlayerVehicleState
                    {
                        VehicleId = string.Empty,
                        Role = string.Empty,
                        Index = -1
                    },
                    Direction = 180.0,
                    Animation = "AmovPercMstpSlowWrflDnon"
                }
            },
            Markers =
            [
                new PersistenceMarker
                {
                    Name = "marker_1",
                    Position = [1000, 2000, 0],
                    Shape = "ICON",
                    Type = "hd_dot",
                    Brush = "Solid",
                    Size = [1, 1],
                    Colour = "ColorRed",
                    Alpha = 1,
                    Direction = 0,
                    Text = "Target"
                }
            ],
            ArmaDateTime = [2035, 6, 15, 14, 30],
            CustomData = new Dictionary<string, object> { ["weather"] = "clear", ["fogLevel"] = 0.1 },
            SavedAt = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc)
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<DomainPersistenceSession>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Key.Should().Be(original.Key);
        deserialized.Objects.Should().HaveCount(2);
        deserialized.Objects[0].Id.Should().Be("obj-1");
        deserialized.Objects[1].Id.Should().Be("obj-2");
        deserialized.DeletedObjects.Should().BeEquivalentTo(original.DeletedObjects);
        deserialized.Players.Should().HaveCount(2);
        deserialized.Players.Should().ContainKey("uid-1");
        deserialized.Players["uid-1"].VehicleState.VehicleId.Should().Be("obj-1");
        deserialized.Players.Should().ContainKey("uid-2");
        deserialized.Markers.Should().HaveCount(1);
        JsonSerializer.Serialize(deserialized.Markers).Should().Be(JsonSerializer.Serialize(original.Markers));
        deserialized.ArmaDateTime.Should().BeEquivalentTo(original.ArmaDateTime);
        deserialized.SavedAt.Should().Be(original.SavedAt);

        JsonSerializer.Serialize(deserialized.CustomData).Should().Be(JsonSerializer.Serialize(original.CustomData));
    }

    [Fact]
    public void RoundTrip_EmptySession_PreservesData()
    {
        var original = new DomainPersistenceSession { Key = "empty-session" };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<DomainPersistenceSession>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Key.Should().Be("empty-session");
        deserialized.Objects.Should().BeEmpty();
        deserialized.DeletedObjects.Should().BeEmpty();
        deserialized.Players.Should().BeEmpty();
        deserialized.Markers.Should().BeEmpty();
        deserialized.ArmaDateTime.Should().BeEmpty();
        deserialized.CustomData.Should().BeEmpty();
    }

    [Fact]
    public void RoundTrip_CustomData_PreservesArbitraryStructure()
    {
        var original = new DomainPersistenceSession
        {
            Key = "custom-data-test",
            CustomData = new Dictionary<string, object>
            {
                ["stringValue"] = "hello",
                ["numberValue"] = 42,
                ["boolValue"] = true,
                ["nestedObject"] = new Dictionary<string, object> { ["inner"] = "value" },
                ["arrayValue"] = new object[] { 1, 2, 3 }
            }
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<DomainPersistenceSession>(json);

        deserialized.Should().NotBeNull();
        deserialized!.CustomData.Should().HaveCount(5);
        JsonSerializer.Serialize(deserialized.CustomData).Should().Be(JsonSerializer.Serialize(original.CustomData));
    }
}
