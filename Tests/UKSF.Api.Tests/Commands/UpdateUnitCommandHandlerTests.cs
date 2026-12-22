using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Commands;

public class UpdateUnitCommandHandlerTests
{
    private readonly string _unitId = ObjectId.GenerateNewId().ToString();
    private readonly string _accountId1 = ObjectId.GenerateNewId().ToString();
    private readonly string _accountId2 = ObjectId.GenerateNewId().ToString();
    private readonly Mock<IUnitsContext> _mockUnitsContext;
    private readonly Mock<IUksfLogger> _mockLogger;
    private readonly Mock<IAccountContext> _mockAccountContext;
    private readonly Mock<IEventBus> _mockEventBus;
    private readonly UpdateUnitCommandHandler _subject;

    public UpdateUnitCommandHandlerTests()
    {
        _mockUnitsContext = new Mock<IUnitsContext>();
        _mockLogger = new Mock<IUksfLogger>();
        _mockAccountContext = new Mock<IAccountContext>();
        _mockEventBus = new Mock<IEventBus>();

        _subject = new UpdateUnitCommandHandler(_mockUnitsContext.Object, _mockLogger.Object, _mockAccountContext.Object, _mockEventBus.Object);
    }

    [Fact]
    public async Task Should_update_unit_fields_via_context()
    {
        var oldUnit = CreateUnit("OldName", "OLD", "tsGroup1", "discordRole1");
        var updatedUnit = CreateUnit("NewName", "NEW", "tsGroup2", "discordRole2");
        updatedUnit.Members = new List<string>();
        var inputUnit = CreateUnit("NewName", "NEW", "tsGroup2", "discordRole2");
        UpdateDefinition<DomainUnit> capturedUpdate = null;

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);
        _mockUnitsContext.Setup(x => x.Update(_unitId, It.IsAny<UpdateDefinition<DomainUnit>>()))
                         .Callback<string, UpdateDefinition<DomainUnit>>((_, update) => capturedUpdate = update)
                         .Returns(Task.CompletedTask);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        var expectedUpdate = Builders<DomainUnit>.Update.Set(x => x.Name, inputUnit.Name)
                                                 .Set(x => x.Shortname, inputUnit.Shortname)
                                                 .Set(x => x.Parent, inputUnit.Parent)
                                                 .Set(x => x.Branch, inputUnit.Branch)
                                                 .Set(x => x.TeamspeakGroup, inputUnit.TeamspeakGroup)
                                                 .Set(x => x.DiscordRoleId, inputUnit.DiscordRoleId)
                                                 .Set(x => x.Callsign, inputUnit.Callsign)
                                                 .Set(x => x.Icon, inputUnit.Icon)
                                                 .Set(x => x.PreferShortname, inputUnit.PreferShortname)
                                                 .RenderUpdate();
        capturedUpdate.Should().NotBeNull();
        capturedUpdate.RenderUpdate().Should().BeEquivalentTo(expectedUpdate);
    }

    [Theory]
    [InlineData("UKSF", true)]
    [InlineData("uksf", false)]
    [InlineData("Alpha", false)]
    public async Task Should_only_accept_a_name_another_unit_has_when_it_is_unchanged(string name, bool accepted)
    {
        var storedUnit = CreateUnit("UKSF", "OLD", "ts1", "dc1");
        var sameName = new DomainUnit { Id = ObjectId.GenerateNewId().ToString(), Name = "UKSF" };
        var otherName = new DomainUnit { Id = ObjectId.GenerateNewId().ToString(), Name = "Alpha" };
        var updatedUnit = CreateUnit(name, "NEW", "ts1", "dc1");
        updatedUnit.Members = new List<string>();
        _mockUnitsContext.Setup(x => x.Get()).Returns([storedUnit, sameName, otherName]);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(storedUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);

        var error = await Record.ExceptionAsync(() => _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, CreateUnit(name, "NEW", "ts1", "dc1"))));

        error?.Message.Should().Be("That unit name is already in use");
        _mockUnitsContext.Verify(x => x.Update(_unitId, It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Exactly(accepted ? 1 : 0));
    }

    [Fact]
    public async Task Should_log_audit_with_shortname()
    {
        var oldUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");
        var updatedUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");
        updatedUnit.Members = new List<string>();
        var inputUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(m => m.Contains("SHORT")), null), Times.Once);
    }

    [Fact]
    public async Task Should_update_account_unit_assignment_when_name_changes()
    {
        var oldUnit = CreateUnit("OldName", "SHORT", "ts1", "dc1");
        var updatedUnit = CreateUnit("NewName", "SHORT", "ts1", "dc1");
        updatedUnit.Members = new List<string>();
        var inputUnit = CreateUnit("NewName", "SHORT", "ts1", "dc1");

        var account1 = new DomainAccount { Id = _accountId1, UnitAssignment = "OldName" };
        var account2 = new DomainAccount { Id = _accountId2, UnitAssignment = "OldName" };

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount> { account1, account2 });

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        _mockAccountContext.Verify(
            x => x.Update(_accountId1, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), "NewName"),
            Times.Once
        );
        _mockAccountContext.Verify(
            x => x.Update(_accountId2, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), "NewName"),
            Times.Once
        );
    }

    [Fact]
    public async Task Should_not_update_account_unit_assignment_when_name_unchanged()
    {
        var oldUnit = CreateUnit("SameName", "SHORT", "ts1", "dc1");
        var updatedUnit = CreateUnit("SameName", "SHORT", "ts1", "dc1");
        updatedUnit.Members = new List<string>();
        var inputUnit = CreateUnit("SameName", "SHORT", "ts1", "dc1");

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        _mockAccountContext.Verify(
            x => x.Update(It.IsAny<string>(), It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), It.IsAny<string>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Should_fire_event_for_each_member_when_teamspeak_group_changes()
    {
        var oldUnit = CreateUnit("Name", "SHORT", "tsOld", "dc1");
        var updatedUnit = CreateUnit("Name", "SHORT", "tsNew", "dc1");
        updatedUnit.Members = new List<string> { _accountId1, _accountId2 };
        var inputUnit = CreateUnit("Name", "SHORT", "tsNew", "dc1");

        var account1 = new DomainAccount { Id = _accountId1 };
        var account2 = new DomainAccount { Id = _accountId2 };

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);
        _mockAccountContext.Setup(x => x.GetSingle(_accountId1)).Returns(account1);
        _mockAccountContext.Setup(x => x.GetSingle(_accountId2)).Returns(account2);

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        _mockEventBus.Verify(x => x.Send(It.IsAny<EventData>(), nameof(UpdateUnitCommandHandler)), Times.Exactly(2));
    }

    [Fact]
    public async Task Should_fire_event_for_each_member_when_discord_role_changes()
    {
        var oldUnit = CreateUnit("Name", "SHORT", "ts1", "dcOld");
        var updatedUnit = CreateUnit("Name", "SHORT", "ts1", "dcNew");
        updatedUnit.Members = new List<string> { _accountId1 };
        var inputUnit = CreateUnit("Name", "SHORT", "ts1", "dcNew");

        var account1 = new DomainAccount { Id = _accountId1 };

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);
        _mockAccountContext.Setup(x => x.GetSingle(_accountId1)).Returns(account1);

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        _mockEventBus.Verify(x => x.Send(It.IsAny<EventData>(), nameof(UpdateUnitCommandHandler)), Times.Once);
    }

    [Fact]
    public async Task Should_not_fire_events_when_neither_teamspeak_nor_discord_changed()
    {
        var oldUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");
        var updatedUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");
        updatedUnit.Members = new List<string> { _accountId1 };
        var inputUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(updatedUnit);

        await _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        _mockEventBus.Verify(x => x.Send(It.IsAny<EventData>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Should_reject_a_new_parent_that_does_not_exist()
    {
        var oldUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");
        var inputUnit = CreateUnit("Name", "SHORT", "ts1", "dc1");
        inputUnit.Parent = ObjectId.GenerateNewId().ToString();

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(oldUnit);
        _mockUnitsContext.Setup(x => x.Get()).Returns(new List<DomainUnit> { oldUnit });

        var act = () => _subject.ExecuteAsync(new UpdateUnitCommand(_unitId, inputUnit));

        (await act.Should().ThrowAsync<BadRequestException>()).WithMessage("Unit not found");
        _mockUnitsContext.Verify(x => x.Update(_unitId, It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Never);
    }

    private DomainUnit CreateUnit(string name, string shortname, string teamspeakGroup, string discordRoleId)
    {
        return new DomainUnit
        {
            Id = _unitId,
            Name = name,
            Shortname = shortname,
            TeamspeakGroup = teamspeakGroup,
            DiscordRoleId = discordRoleId,
            Members = new List<string>()
        };
    }
}
