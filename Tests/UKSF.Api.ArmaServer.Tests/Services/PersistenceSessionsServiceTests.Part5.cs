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
    public async Task HandleSaveAsync_WithSqfNotationPayload_SavesParsedSession()
    {
        const string sqfPayload = "[[\"dateTime\",[2026,5,2,14,18]]," +
                                  "[\"deletedObjects\",[\"obsolete-1\"]]," +
                                  "[\"mapMarkers\",[]]," +
                                  "[\"objects\",[" +
                                  "[[\"id\",\"sqf-obj-1\"]," +
                                  "[\"type\",\"B_MRAP_01_F\"]," +
                                  "[\"position\",[100.5,200.3,0.1]]," +
                                  "[\"vectorDirUp\",[[1,0,0],[0,0,1]]]," +
                                  "[\"damage\",0.25]," +
                                  "[\"fuel\",0.8]," +
                                  "[\"turretWeapons\",[]]," +
                                  "[\"turretMagazines\",[]]," +
                                  "[\"pylonLoadout\",[]]," +
                                  "[\"logistics\",[-1,-1,-1]]," +
                                  "[\"attached\",[]]," +
                                  "[\"rackChannels\",[]]," +
                                  "[\"aceCargo\",[]]," +
                                  "[\"inventory\",[[[],[]],[[],[]],[[],[]],[[],[]]]]," +
                                  "[\"aceFortify\",[false,\"west\"]]," +
                                  "[\"aceMedical\",[0,false,false]]," +
                                  "[\"aceRepair\",[0,0]]," +
                                  "[\"customName\",\"\"]]" +
                                  "]]," +
                                  "[\"players\",[[\"7656119800001\",[" +
                                  "[\"position\",[50,60,0]]," +
                                  "[\"vehicleState\",[\"\",\"\",-1]]," +
                                  "[\"direction\",180]," +
                                  "[\"animation\",\"AmovPercMstpSnonWnonDnon\"]," +
                                  "[\"loadout\",[]]," +
                                  "[\"damage\",0]," +
                                  "[\"aceMedical\",[]]," +
                                  "[\"earplugs\",false]," +
                                  "[\"attachedItems\",[]]," +
                                  "[\"radios\",[]]," +
                                  "[\"diveState\",[false]]" +
                                  "]]]]" +
                                  "]";

        DomainPersistenceSession savedSession = null;
        _mockContext.Setup(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), It.IsAny<string>()))
                    .Callback<DomainPersistenceSession, string>((s, _) => savedSession = s)
                    .ReturnsAsync(true);

        await _subject.HandleSaveAsync("sqf-key", "session-id", SqfToDict(sqfPayload));

        savedSession.Should().NotBeNull();
        savedSession!.Key.Should().Be("sqf-key");
        savedSession.ArmaDateTime.Should().BeEquivalentTo(new[] { 2026, 5, 2, 14, 18 });
        savedSession.DeletedObjects.Should().ContainSingle().Which.Should().Be("obsolete-1");
        savedSession.Objects.Should().HaveCount(1);
        savedSession.Objects[0].Id.Should().Be("sqf-obj-1");
        savedSession.Objects[0].Type.Should().Be("B_MRAP_01_F");
        savedSession.Objects[0].Position.Should().BeEquivalentTo(new[] { 100.5, 200.3, 0.1 });
        savedSession.Objects[0].Damage.Should().Be(0.25);
        savedSession.Objects[0].Fuel.Should().Be(0.8);
        savedSession.Players.Should().ContainKey("7656119800001");
        savedSession.Players["7656119800001"].Animation.Should().Be("AmovPercMstpSnonWnonDnon");
        savedSession.Players["7656119800001"].Direction.Should().Be(180.0);
    }

    [Fact]
    public async Task HandleSaveAsync_WithUnexpectedDataType_RejectsWithoutSaving()
    {
        var act = () => _subject.HandleSaveAsync("bad-key", string.Empty, 42L);

        await act.Should().ThrowAsync<PersistenceSaveRejectedException>().WithMessage("*unexpected type*bad-key*");
        _mockContext.Verify(x => x.SaveIfNewer(It.IsAny<DomainPersistenceSession>(), It.IsAny<string>()), Times.Never);
    }
}
