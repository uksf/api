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
    public async Task RemoveMember_By_UnitName_Should_Not_Remove_If_Unit_Not_Found()
    {
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(null);

        await _unitsService.RemoveMember(_memberId, "NonExistentUnit");

        _mockUnitsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Never);
    }

    [Fact]
    public void HasMember_Should_Return_True_When_Unit_Has_Member()
    {
        var unit = new DomainUnit { Id = _unitId, Members = [_memberId] };
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(unit);

        var result = _unitsService.HasMember(_unitId, _memberId);

        result.Should().BeTrue();
    }

    [Fact]
    public void HasMember_Should_Return_False_When_Unit_Does_Not_Have_Member()
    {
        var unit = new DomainUnit { Id = _unitId, Members = [] };
        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(unit);

        var result = _unitsService.HasMember(_unitId, _memberId);

        result.Should().BeFalse();
    }

    [Fact]
    public void GetRoot_Should_Return_Combat_Root_Unit()
    {
        var combatRoot = new DomainUnit
        {
            Id = _combatRootId,
            Branch = UnitBranch.Combat,
            Parent = ObjectId.Empty.ToString()
        };
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(combatRoot);

        var result = _unitsService.GetRoot();

        result.Should().Be(combatRoot);
        result.Branch.Should().Be(UnitBranch.Combat);
    }

    [Fact]
    public void GetAuxiliaryRoot_Should_Return_Auxiliary_Root_Unit()
    {
        var auxiliaryRoot = new DomainUnit
        {
            Id = _auxiliaryRootId,
            Branch = UnitBranch.Auxiliary,
            Parent = ObjectId.Empty.ToString()
        };
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(auxiliaryRoot);

        var result = _unitsService.GetAuxiliaryRoot();

        result.Should().Be(auxiliaryRoot);
        result.Branch.Should().Be(UnitBranch.Auxiliary);
    }

    [Fact]
    public void GetParent_Should_Return_Parent_Unit()
    {
        var parentId = ObjectId.GenerateNewId().ToString();
        var parent = new DomainUnit { Id = parentId, Name = "Parent Unit" };
        var child = new DomainUnit
        {
            Id = _unitId,
            Name = "Child Unit",
            Parent = parentId
        };

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(parent);

        var result = _unitsService.GetParent(child);

        result.Should().Be(parent);
    }

    [Fact]
    public void GetParent_Should_Return_Null_When_No_Parent()
    {
        var unit = new DomainUnit
        {
            Id = _unitId,
            Name = "Root Unit",
            Parent = string.Empty
        };

        var result = _unitsService.GetParent(unit);

        result.Should().BeNull();
    }

    [Fact]
    public void GetChildren_Should_Return_Child_Units()
    {
        var parent = new DomainUnit { Id = _unitId, Name = "Parent Unit" };
        var child1 = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Child 1",
            Parent = _unitId
        };
        var child2 = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Child 2",
            Parent = _unitId
        };

        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit> { child1, child2 });

        var result = _unitsService.GetChildren(parent).ToList();

        result.Should().HaveCount(2);
        result.Should().Contain(child1);
        result.Should().Contain(child2);
    }

    [Fact]
    public void GetAllChildren_Should_Return_All_Descendant_Units()
    {
        var parent = new DomainUnit { Id = _unitId, Name = "Parent Unit" };
        var child1Id = ObjectId.GenerateNewId().ToString();
        var child1 = new DomainUnit
        {
            Id = child1Id,
            Name = "Child 1",
            Parent = _unitId
        };
        var grandchild = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Grandchild",
            Parent = child1Id
        };

        _mockUnitsContext.SetupSequence(x => x.Get(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns(new List<DomainUnit> { child1 })
                         .Returns(new List<DomainUnit> { grandchild })
                         .Returns(new List<DomainUnit>());

        var result = _unitsService.GetAllChildren(parent).ToList();

        result.Should().HaveCount(2);
        result.Should().Contain(child1);
        result.Should().Contain(grandchild);
    }

    [Fact]
    public void GetAllChildren_With_IncludeParent_Should_Include_Parent_Unit()
    {
        var parent = new DomainUnit { Id = _unitId, Name = "Parent Unit" };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit>());

        var result = _unitsService.GetAllChildren(parent, true).ToList();

        result.Should().HaveCount(1);
        result.Should().Contain(parent);
    }

    [Fact]
    public void GetChainString_Should_Return_Unit_Chain_String()
    {
        var grandparentId = ObjectId.GenerateNewId().ToString();
        var parentId = ObjectId.GenerateNewId().ToString();
        var grandparent = new DomainUnit
        {
            Id = grandparentId,
            Name = "UKSF",
            Parent = ObjectId.Empty.ToString()
        };
        var parent = new DomainUnit
        {
            Id = parentId,
            Name = "SFSG",
            Parent = grandparentId
        };
        var unit = new DomainUnit
        {
            Id = _unitId,
            Name = "1 Section",
            Parent = parentId
        };

        _mockUnitsContext.SetupSequence(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(parent).Returns(grandparent).Returns((DomainUnit)null);

        var result = _unitsService.GetChainString(unit);

        result.Should().Be("1 Section, SFSG, UKSF");
    }

    [Fact]
    public void GetUnitDepth_Should_Return_Zero_For_Root_Unit()
    {
        var rootUnit = new DomainUnit
        {
            Id = _combatRootId,
            Name = "Root",
            Parent = ObjectId.Empty.ToString()
        };

        var result = _unitsService.GetUnitDepth(rootUnit);

        result.Should().Be(0);
    }
}
