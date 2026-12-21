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
    private readonly Mock<IUnitsContext> _mockUnitsContext;
    private readonly Mock<IAccountContext> _mockAccountContext;
    private readonly Mock<IChainOfCommandService> _mockChainOfCommandService;
    private readonly Mock<IDisplayNameService> _mockDisplayNameService;
    private readonly Mock<IMedicAttachmentService> _mockMedicAttachmentService;
    private readonly Mock<IVariablesContext> _mockVariablesContext;
    private readonly UnitsService _unitsService;

    private readonly string _combatRootId = ObjectId.GenerateNewId().ToString();
    private readonly string _auxiliaryRootId = ObjectId.GenerateNewId().ToString();
    private readonly string _unitId = ObjectId.GenerateNewId().ToString();
    private readonly string _memberId = ObjectId.GenerateNewId().ToString();

    public UnitsServiceTests()
    {
        _mockUnitsContext = new Mock<IUnitsContext>();
        var mockRanksService = new Mock<IRanksService>();
        _mockChainOfCommandService = new Mock<IChainOfCommandService>();
        _mockDisplayNameService = new Mock<IDisplayNameService>();
        _mockAccountContext = new Mock<IAccountContext>();
        var mockUnitMapper = new Mock<IUnitMapper>();
        _mockMedicAttachmentService = new Mock<IMedicAttachmentService>();
        _mockVariablesContext = new Mock<IVariablesContext>();

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());

        _unitsService = new UnitsService(
            _mockUnitsContext.Object,
            mockRanksService.Object,
            _mockChainOfCommandService.Object,
            _mockDisplayNameService.Object,
            _mockAccountContext.Object,
            mockUnitMapper.Object,
            _mockMedicAttachmentService.Object,
            _mockVariablesContext.Object
        );
    }

    [Fact]
    public async Task RemoveMember_From_SFM_Unit_Should_Sever_Medic_Attachment()
    {
        var sfmUnitId = "sfm";
        var sfmVariable = new DomainVariableItem { Key = "UNIT_ID_SFM", Item = sfmUnitId };
        var sfmUnit = new DomainUnit
        {
            Id = sfmUnitId,
            Name = "SFM",
            Members = [_memberId]
        };

        _mockVariablesContext.Setup(x => x.GetSingle("UNIT_ID_SFM")).Returns(sfmVariable);
        _mockMedicAttachmentService.Setup(x => x.SeverAttachment(_memberId, It.IsAny<string>())).ReturnsAsync(true);

        await _unitsService.RemoveMember(_memberId, sfmUnit);

        _mockMedicAttachmentService.Verify(x => x.SeverAttachment(_memberId, It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task RemoveMember_From_Non_SFM_Unit_Should_Not_Sever_Medic_Attachment()
    {
        var sfmUnitId = "sfm";
        var sfmVariable = new DomainVariableItem { Key = "UNIT_ID_SFM", Item = sfmUnitId };
        var otherUnit = new DomainUnit
        {
            Id = "other",
            Name = "Other Unit",
            Members = [_memberId]
        };

        _mockVariablesContext.Setup(x => x.GetSingle("UNIT_ID_SFM")).Returns(sfmVariable);

        await _unitsService.RemoveMember(_memberId, otherUnit);

        _mockMedicAttachmentService.Verify(x => x.SeverAttachment(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RemoveMember_When_SFM_Variable_Missing_Should_Not_Throw()
    {
        var sfmUnit = new DomainUnit
        {
            Id = "sfm",
            Name = "SFM",
            Members = [_memberId]
        };
        _mockVariablesContext.Setup(x => x.GetSingle("UNIT_ID_SFM")).Returns((DomainVariableItem)null);

        var act = async () => await _unitsService.RemoveMember(_memberId, sfmUnit);

        await act.Should().NotThrowAsync();
        _mockMedicAttachmentService.Verify(x => x.SeverAttachment(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void GetSortedUnits_Should_Return_Combat_Then_Auxiliary_Units_In_Order()
    {
        var combatRoot = new DomainUnit
        {
            Id = _combatRootId,
            Name = "UKSF",
            Branch = UnitBranch.Combat,
            Parent = ObjectId.Empty.ToString(),
            Order = 0
        };
        var combatChild1 = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "SFSG",
            Branch = UnitBranch.Combat,
            Parent = _combatRootId,
            Order = 1
        };
        var combatChild2 = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "JSFAW",
            Branch = UnitBranch.Combat,
            Parent = _combatRootId,
            Order = 0
        };

        var auxiliaryRoot = new DomainUnit
        {
            Id = _auxiliaryRootId,
            Name = "ELCOM",
            Branch = UnitBranch.Auxiliary,
            Parent = ObjectId.Empty.ToString(),
            Order = 0
        };
        var auxiliaryChild = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "SR1",
            Branch = UnitBranch.Auxiliary,
            Parent = _auxiliaryRootId,
            Order = 0
        };

        var secondaryRoot = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "SECONDARY",
            Branch = UnitBranch.Secondary,
            Parent = ObjectId.Empty.ToString(),
            Order = 0
        };

        _mockUnitsContext.Setup(x => x.GetSingle(It.Is<Func<DomainUnit, bool>>(f => f(combatRoot) && !f(auxiliaryRoot) && !f(secondaryRoot))))
                         .Returns(combatRoot);
        _mockUnitsContext.Setup(x => x.GetSingle(It.Is<Func<DomainUnit, bool>>(f => f(auxiliaryRoot) && !f(combatRoot) && !f(secondaryRoot))))
                         .Returns(auxiliaryRoot);
        _mockUnitsContext.Setup(x => x.GetSingle(It.Is<Func<DomainUnit, bool>>(f => f(secondaryRoot) && !f(combatRoot) && !f(auxiliaryRoot))))
                         .Returns(secondaryRoot);
        _mockUnitsContext.Setup(x => x.Get(It.Is<Func<DomainUnit, bool>>(f => f(combatChild1) && f(combatChild2) && !f(auxiliaryChild))))
                         .Returns(new List<DomainUnit> { combatChild2, combatChild1 });
        _mockUnitsContext.Setup(x => x.Get(It.Is<Func<DomainUnit, bool>>(f => f(auxiliaryChild) && !f(combatChild1))))
                         .Returns(new List<DomainUnit> { auxiliaryChild });
        _mockUnitsContext.Setup(x => x.Get(It.Is<Func<DomainUnit, bool>>(f => f(secondaryRoot)))).Returns(new List<DomainUnit>());

        var result = _unitsService.GetSortedUnits().ToList();

        result.Should().HaveCount(6);
        result[0].Should().Be(combatRoot);
        result[1].Should().Be(combatChild2);
        result[2].Should().Be(combatChild1);
        result[3].Should().Be(auxiliaryRoot);
        result[4].Should().Be(auxiliaryChild);
        result[5].Should().Be(secondaryRoot);
    }

    [Fact]
    public void GetSortedUnits_With_Predicate_Should_Filter_Results()
    {
        var combatRoot = new DomainUnit
        {
            Id = _combatRootId,
            Name = "UKSF",
            Branch = UnitBranch.Combat,
            Parent = ObjectId.Empty.ToString()
        };
        var auxiliaryRoot = new DomainUnit
        {
            Id = _auxiliaryRootId,
            Name = "ELCOM",
            Branch = UnitBranch.Auxiliary,
            Parent = ObjectId.Empty.ToString()
        };
        var secondaryRoot = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "SECONDARY",
            Branch = UnitBranch.Secondary,
            Parent = ObjectId.Empty.ToString()
        };

        _mockUnitsContext.Setup(x => x.GetSingle(It.Is<Func<DomainUnit, bool>>(f => f(combatRoot) && !f(auxiliaryRoot) && !f(secondaryRoot))))
                         .Returns(combatRoot);
        _mockUnitsContext.Setup(x => x.GetSingle(It.Is<Func<DomainUnit, bool>>(f => f(auxiliaryRoot) && !f(combatRoot) && !f(secondaryRoot))))
                         .Returns(auxiliaryRoot);
        _mockUnitsContext.Setup(x => x.GetSingle(It.Is<Func<DomainUnit, bool>>(f => f(secondaryRoot) && !f(combatRoot) && !f(auxiliaryRoot))))
                         .Returns(secondaryRoot);
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit>());

        var result = _unitsService.GetSortedUnits(x => x.Branch == UnitBranch.Combat).ToList();

        result.Should().HaveCount(1);
        result[0].Should().Be(combatRoot);
    }

    [Fact]
    public async Task AddMember_Should_Add_Member_To_Unit()
    {
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        await _unitsService.AddMember(_memberId, _unitId);

        _mockUnitsContext.Verify(x => x.Update(_unitId, It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Once);
    }

    [Fact]
    public async Task AddMember_Should_Not_Add_If_Already_Member()
    {
        var unit = new DomainUnit { Id = _unitId, Members = [_memberId] };
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        await _unitsService.AddMember(_memberId, _unitId);

        _mockUnitsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Never);
    }

    [Fact]
    public async Task RemoveMember_By_UnitName_Should_Remove_Member()
    {
        var unit = new DomainUnit
        {
            Id = _unitId,
            Name = "Test Unit",
            Members = [_memberId]
        };
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        await _unitsService.RemoveMember(_memberId, "Test Unit");

        _mockUnitsContext.Verify(x => x.Update(_unitId, It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Once);
    }
}
