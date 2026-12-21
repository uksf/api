using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services.Units;

public partial class UnitsServiceTests
{
    [Fact]
    public void GetUnitDepth_Should_Return_One_For_Child_Of_Root()
    {
        var rootUnit = new DomainUnit
        {
            Id = _combatRootId,
            Name = "Root",
            Parent = ObjectId.Empty.ToString()
        };
        var childUnit = new DomainUnit
        {
            Id = _unitId,
            Name = "Child",
            Parent = _combatRootId
        };

        _mockUnitsContext.Setup(x => x.GetSingle(_combatRootId)).Returns(rootUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(ObjectId.Empty.ToString())).Returns((DomainUnit)null);

        var result = _unitsService.GetUnitDepth(childUnit);

        result.Should().Be(1);
    }

    [Fact]
    public void GetUnitDepth_Should_Return_Two_For_Grandchild()
    {
        var parentId = ObjectId.GenerateNewId().ToString();
        var rootUnit = new DomainUnit
        {
            Id = _combatRootId,
            Name = "Root",
            Parent = ObjectId.Empty.ToString()
        };
        var parentUnit = new DomainUnit
        {
            Id = parentId,
            Name = "Parent",
            Parent = _combatRootId
        };
        var grandchild = new DomainUnit
        {
            Id = _unitId,
            Name = "Grandchild",
            Parent = parentId
        };

        _mockUnitsContext.Setup(x => x.GetSingle(parentId)).Returns(parentUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_combatRootId)).Returns(rootUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(ObjectId.Empty.ToString())).Returns((DomainUnit)null);

        var result = _unitsService.GetUnitDepth(grandchild);

        result.Should().Be(2);
    }

    [Fact]
    public void AnyChildHasMember_Should_Return_True_When_Child_Has_Member()
    {
        var childId = ObjectId.GenerateNewId().ToString();
        var parent = new DomainUnit
        {
            Id = _unitId,
            Name = "Parent",
            Members = new List<string>()
        };
        var child = new DomainUnit
        {
            Id = childId,
            Name = "Child",
            Parent = _unitId,
            Members = new List<string> { _memberId }
        };

        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(parent);
        _mockUnitsContext.SetupSequence(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit> { child }).Returns(new List<DomainUnit>());

        var result = _unitsService.AnyChildHasMember(_unitId, _memberId);

        result.Should().BeTrue();
    }

    [Fact]
    public void AnyChildHasMember_Should_Return_False_When_No_Child_Has_Member()
    {
        var childId = ObjectId.GenerateNewId().ToString();
        var parent = new DomainUnit
        {
            Id = _unitId,
            Name = "Parent",
            Members = new List<string>()
        };
        var child = new DomainUnit
        {
            Id = childId,
            Name = "Child",
            Parent = _unitId,
            Members = new List<string>()
        };

        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(parent);
        _mockUnitsContext.SetupSequence(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit> { child }).Returns(new List<DomainUnit>());

        var result = _unitsService.AnyChildHasMember(_unitId, _memberId);

        result.Should().BeFalse();
    }

    [Fact]
    public void AnyParentHasMember_Should_Return_True_When_Parent_Has_Member()
    {
        var parentId = ObjectId.GenerateNewId().ToString();
        var parent = new DomainUnit
        {
            Id = parentId,
            Name = "Parent",
            Parent = "",
            Members = new List<string> { _memberId }
        };
        var unit = new DomainUnit
        {
            Id = _unitId,
            Name = "Unit",
            Parent = parentId,
            Members = new List<string>()
        };

        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(unit);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(parent);

        var result = _unitsService.AnyParentHasMember(_unitId, _memberId);

        result.Should().BeTrue();
    }

    [Fact]
    public void AnyParentHasMember_Should_Return_False_When_No_Parent_Has_Member()
    {
        var parentId = ObjectId.GenerateNewId().ToString();
        var parent = new DomainUnit
        {
            Id = parentId,
            Name = "Parent",
            Parent = "",
            Members = new List<string>()
        };
        var unit = new DomainUnit
        {
            Id = _unitId,
            Name = "Unit",
            Parent = parentId,
            Members = new List<string>()
        };

        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(unit);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(parent);

        var result = _unitsService.AnyParentHasMember(_unitId, _memberId);

        result.Should().BeFalse();
    }

    [Fact]
    public void GetSecondaryRoot_Should_Return_Secondary_Root_Unit()
    {
        var secondaryRootId = ObjectId.GenerateNewId().ToString();
        var secondaryRoot = new DomainUnit
        {
            Id = secondaryRootId,
            Branch = UnitBranch.Secondary,
            Parent = ObjectId.Empty.ToString()
        };
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(secondaryRoot);

        var result = _unitsService.GetSecondaryRoot();

        result.Should().Be(secondaryRoot);
        result.Branch.Should().Be(UnitBranch.Secondary);
    }

    [Fact]
    public void MapUnitMembers_Should_Include_Attached_Medic_With_IsAttachedMedic_True()
    {
        var troop = new DomainUnit
        {
            Id = "troop",
            Name = "3 Troop",
            Members = [],
            ChainOfCommand = new ChainOfCommand()
        };
        var medic = new DomainAccount
        {
            Id = "medic",
            AttachedTroop = "troop",
            Firstname = "M",
            Lastname = "Edic"
        };

        _mockAccountContext.Setup(x => x.Get(It.Is<Func<DomainAccount, bool>>(f => f(medic)))).Returns(new List<DomainAccount> { medic });
        _mockAccountContext.Setup(x => x.GetSingle("medic")).Returns(medic);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(medic)).Returns("Pvt.Edic");

        var result = _unitsService.MapUnitMembers(troop).ToList();

        result.Should().HaveCount(1);
        result[0].IsAttachedMedic.Should().BeTrue();
        result[0].Name.Should().Be("Pvt.Edic");
    }

    [Fact]
    public void MapUnitMembers_Should_Set_AttachedTroopName_For_Organic_Member_With_Attachment()
    {
        var troop = new DomainUnit
        {
            Id = "troop",
            Name = "3 Troop",
            Members = [],
            ChainOfCommand = new ChainOfCommand()
        };
        var sfmMemberId = ObjectId.GenerateNewId().ToString();
        var sfmUnit = new DomainUnit
        {
            Id = "sfm",
            Name = "SFM",
            Members = [sfmMemberId],
            ChainOfCommand = new ChainOfCommand()
        };
        var sfmMember = new DomainAccount
        {
            Id = sfmMemberId,
            AttachedTroop = "troop",
            Firstname = "J",
            Lastname = "Smith"
        };

        _mockAccountContext.Setup(x => x.GetSingle(sfmMemberId)).Returns(sfmMember);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());
        _mockUnitsContext.Setup(x => x.GetSingle("troop")).Returns(troop);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(sfmMember)).Returns("Pvt.Smith");

        var result = _unitsService.MapUnitMembers(sfmUnit).ToList();

        result.Should().HaveCount(1);
        result[0].AttachedTroopName.Should().Be("3 Troop");
    }
}
