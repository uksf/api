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
    private readonly Mock<IPersistenceSessionsContext> _mockContext = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();

    private readonly PersistenceSessionsService _subject;

    public PersistenceSessionsServiceTests()
    {
        _subject = new PersistenceSessionsService(_mockContext.Object, _mockLogger.Object);
    }

    private static Dictionary<string, object> JsonToDict(string json)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new PersistenceTypeConverter() } };
        return JsonSerializer.Deserialize<Dictionary<string, object>>(json, options) ?? new();
    }

    private static Dictionary<string, object> SqfToDict(string sqf) =>
        UKSF.Api.ArmaServer.Converters.PersistenceConversionHelpers.ToDict(SqfNotationParser.ParseAndNormalize(sqf));

    [Fact]
    public void Load_WithExistingKey_ReturnsSession()
    {
        var session = new DomainPersistenceSession { Key = "test-key" };
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainPersistenceSession, bool>>())).Returns(session);

        var result = _subject.Load("test-key");

        result.Should().NotBeNull();
        result!.Key.Should().Be("test-key");
    }

    [Fact]
    public void Load_WithMissingKey_ReturnsNull()
    {
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainPersistenceSession, bool>>())).Returns((DomainPersistenceSession)null);

        var result = _subject.Load("nonexistent-key");

        result.Should().BeNull();
    }

    [Fact]
    public async Task SaveAsync_PassesStampedSessionToConditionalWrite()
    {
        var enqueuedAt = new DateTime(2026, 10, 9, 18, 14, 21, DateTimeKind.Utc);
        var before = DateTime.UtcNow;
        DomainPersistenceSession written = null;
        _mockContext.Setup(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), "session-1"))
                    .Callback<DomainPersistenceSession, string>((s, _) => written = s)
                    .ReturnsAsync(true);

        var applied = await _subject.SaveAsync("new-key", new DomainPersistenceSession(), "session-1", enqueuedAt);

        applied.Should().BeTrue();
        written.Key.Should().Be("new-key");
        written.SaveEnqueuedAt.Should().Be(enqueuedAt);
        written.SavedAt.Should().BeOnOrAfter(before);
    }

    [Fact]
    public async Task SaveAsync_WhenStoredSaveIsNewer_ReturnsFalse()
    {
        _mockContext.Setup(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), It.IsAny<string>())).ReturnsAsync(false);

        var applied = await _subject.SaveAsync("key", new DomainPersistenceSession(), "session-1", DateTime.UtcNow);

        applied.Should().BeFalse();
    }

    [Fact]
    public async Task HandleSaveAsync_DeserialisesAndSavesSession()
    {
        var sessionData = new Dictionary<string, object>
        {
            ["objects"] = new List<object>(),
            ["players"] = new Dictionary<string, object>(),
            ["mapMarkers"] = new List<object>()
        };

        await _subject.HandleSaveAsync("save-key", string.Empty, sessionData);

        _mockContext.Verify(x => x.SaveIfNewer(It.Is<DomainPersistenceSession>(s => s.Key == "save-key"), string.Empty), Times.Once);
    }

    [Fact]
    public async Task HandleSaveAsync_PreservesObjectAndPlayerData()
    {
        const string json = """
                            {
                                "objects": [
                                    {"id":"obj-1","type":"B_MRAP_01_F","position":[100.5,200.3,0.1],"vectorDirUp":[[0,1,0],[0,0,1]],"damage":0.25,"fuel":0.8,"turretWeapons":[],"turretMagazines":[],"pylonLoadout":[],"logistics":[],"attached":[],"rackChannels":[],"aceCargo":[],"inventory":[[[],[]],[[],[]],[[],[]],[[],[]]],"aceFortify":[false,""],"aceMedical":[0,false,false],"aceRepair":[0,0],"customName":""}
                                ],
                                "players": {"player-uid": {"position":[50.0,60.0,0.0],"direction":180.0,"animation":"AmovPercMstpSnonWnonDnon","vehicleState":["","",-1],"loadout":[],"damage":0,"aceMedical":[],"earplugs":false,"attachedItems":[],"radios":[],"diveState":[false]}},
                                "mapMarkers": []
                            }
                            """;
        var sessionData = JsonToDict(json);

        DomainPersistenceSession savedSession = null;
        _mockContext.Setup(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), It.IsAny<string>()))
                    .Callback<DomainPersistenceSession, string>((s, _) => savedSession = s)
                    .ReturnsAsync(true);

        await _subject.HandleSaveAsync("preserve-key", string.Empty, sessionData);

        savedSession.Should().NotBeNull();
        savedSession!.Objects.Should().HaveCount(1);
        savedSession.Objects[0].Id.Should().Be("obj-1");
        savedSession.Objects[0].Type.Should().Be("B_MRAP_01_F");
        savedSession.Objects[0].Position.Should().BeEquivalentTo(new[] { 100.5, 200.3, 0.1 });
        savedSession.Players.Should().ContainKey("player-uid");
        savedSession.Players["player-uid"].Animation.Should().Be("AmovPercMstpSnonWnonDnon");
    }

    [Fact]
    public async Task HandleSaveAsync_WithEmptyData_RejectsWithoutSaving()
    {
        var act = () => _subject.HandleSaveAsync("bad-key", string.Empty, new Dictionary<string, object>());

        await act.Should().ThrowAsync<PersistenceSaveRejectedException>().WithMessage("*empty*bad-key*");
        _mockContext.Verify(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void RoundTrip_ObjectWithAllFields_PreservesData()
    {
        var original = new PersistenceObject
        {
            Id = "obj-all-fields",
            Type = "B_Heli_Transport_01_F",
            Position = [1234.56, 5678.90, 15.3],
            VectorDirUp = [new double[] { 0.0, 0.8, 0.0 }, new double[] { 0.0, 0.0, 1.0 }],
            Damage = 0.35,
            Fuel = 0.72,
            TurretWeapons =
            [
                new TurretWeaponsEntry { TurretPath = [0, 1], Weapons = ["LMG_Minigun", "missiles_DAR"] }
            ],
            TurretMagazines =
            [
                new TurretMagazineEntry
                {
                    ClassName = "200Rnd_65x39_cased_Box",
                    TurretPath = [0],
                    AmmoCount = 200
                }
            ],
            PylonLoadout =
            [
                new PylonEntry { Magazine = "PylonMissile_1Rnd_Missile_AA_04_F", Ammo = 1 },
                new PylonEntry { Magazine = "PylonRack_12Rnd_missiles", Ammo = 12 }
            ],
            Logistics = [100.0, 50.0, 75.0, 200.0],
            Attached =
            [
                new AttachedObject { ClassName = "ACE_IR_Strobe_Effect", Offset = [0.0, 0.0, 1.5] }
            ],
            RackChannels = [0, 1, 2],
            AceCargo =
            [
                new AceCargoEntry { ClassName = "Box_IND_Ammo_F", CustomName = "Ammo Box" }
            ],
            Inventory =
                new InventoryContainer
                {
                    Weapons = new CargoSlot { ClassNames = ["item1"], Counts = [1] }, Magazines = new CargoSlot { ClassNames = ["mag1"], Counts = [10] }
                },
            AceFortify = new AceFortifyState { IsAceFortification = false, Side = "WEST" },
            AceMedical = new ObjectMedicalState
            {
                MedicClass = 0,
                MedicalVehicle = false,
                MedicalFacility = false
            },
            AceRepair = new ObjectRepairState { RepairVehicle = 0, RepairFacility = 0 },
            CustomName = "Custom Helicopter"
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Id.Should().Be(original.Id);
        deserialized.Type.Should().Be(original.Type);
        deserialized.Position.Should().BeEquivalentTo(original.Position);
        deserialized.VectorDirUp.Should().BeEquivalentTo(original.VectorDirUp);
        deserialized.Damage.Should().Be(original.Damage);
        deserialized.Fuel.Should().Be(original.Fuel);
        deserialized.CustomName.Should().Be(original.CustomName);
        deserialized.Logistics.Should().BeEquivalentTo(original.Logistics);

        deserialized.TurretWeapons.Should().HaveCount(1);
        deserialized.TurretWeapons[0].TurretPath.Should().BeEquivalentTo(new[] { 0, 1 });
        deserialized.TurretWeapons[0].Weapons.Should().BeEquivalentTo(new[] { "LMG_Minigun", "missiles_DAR" });

        deserialized.TurretMagazines.Should().HaveCount(1);
        deserialized.TurretMagazines[0].ClassName.Should().Be("200Rnd_65x39_cased_Box");
        deserialized.TurretMagazines[0].TurretPath.Should().BeEquivalentTo(new[] { 0 });

        deserialized.PylonLoadout.Should().HaveCount(2);
        deserialized.PylonLoadout[0].Magazine.Should().Be("PylonMissile_1Rnd_Missile_AA_04_F");
        deserialized.PylonLoadout[0].Ammo.Should().Be(1);

        deserialized.Attached.Should().HaveCount(1);
        deserialized.Attached[0].ClassName.Should().Be("ACE_IR_Strobe_Effect");
        deserialized.Attached[0].Offset.Should().BeEquivalentTo(new[] { 0.0, 0.0, 1.5 });

        deserialized.RackChannels.Should().BeEquivalentTo(new[] { 0, 1, 2 });

        deserialized.AceCargo.Should().HaveCount(1);
        deserialized.AceCargo[0].ClassName.Should().Be("Box_IND_Ammo_F");
        deserialized.AceCargo[0].CustomName.Should().Be("Ammo Box");

        deserialized.Inventory.Weapons.ClassNames.Should().BeEquivalentTo(new[] { "item1" });
        deserialized.Inventory.Magazines.ClassNames.Should().BeEquivalentTo(new[] { "mag1" });

        deserialized.AceFortify.IsAceFortification.Should().BeFalse();
        deserialized.AceFortify.Side.Should().Be("WEST");

        deserialized.AceMedical.MedicClass.Should().Be(0);
        deserialized.AceMedical.MedicalVehicle.Should().BeFalse();

        deserialized.AceRepair.RepairVehicle.Should().Be(0);
        deserialized.AceRepair.RepairFacility.Should().Be(0);
    }

    [Fact]
    public void RoundTrip_ObjectWithDefaults_PreservesData()
    {
        var original = new PersistenceObject();

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<PersistenceObject>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Id.Should().Be(string.Empty);
        deserialized.Type.Should().Be(string.Empty);
        deserialized.Position.Should().BeEmpty();
        deserialized.VectorDirUp.Should().BeEmpty();
        deserialized.Damage.Should().Be(0);
        deserialized.Fuel.Should().Be(0);
        deserialized.TurretWeapons.Should().BeEmpty();
        deserialized.TurretMagazines.Should().BeEmpty();
        deserialized.PylonLoadout.Should().BeEmpty();
        deserialized.Logistics.Should().BeEmpty();
        deserialized.Attached.Should().BeEmpty();
        deserialized.RackChannels.Should().BeEmpty();
        deserialized.AceCargo.Should().BeEmpty();
        deserialized.Inventory.Should().NotBeNull();
        deserialized.AceFortify.Should().NotBeNull();
        deserialized.AceMedical.Should().NotBeNull();
        deserialized.AceRepair.Should().NotBeNull();
        deserialized.CustomName.Should().Be(string.Empty);
    }
}
