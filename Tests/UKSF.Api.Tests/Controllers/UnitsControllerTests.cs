using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class UnitsControllerTests
{
    private readonly Mock<IAccountContext> _mockAccountContext;
    private readonly Mock<IUnitsContext> _mockUnitsContext;
    private readonly Mock<IUnitsService> _mockUnitsService;
    private readonly Mock<IGetUnitTreeQuery> _mockGetUnitTreeQuery;
    private readonly Mock<IUnitTreeMapper> _mockUnitTreeMapper;
    private readonly Mock<IMedicAttachmentService> _mockMedicAttachmentService;
    private readonly UnitsController _controller;

    private readonly string _accountId = ObjectId.GenerateNewId().ToString();

    public UnitsControllerTests()
    {
        _mockAccountContext = new Mock<IAccountContext>();
        _mockUnitsContext = new Mock<IUnitsContext>();
        _mockUnitsService = new Mock<IUnitsService>();
        var mockAssignmentService = new Mock<IAssignmentService>();
        var mockNotificationsService = new Mock<INotificationsService>();
        var mockLogger = new Mock<IUksfLogger>();
        _mockGetUnitTreeQuery = new Mock<IGetUnitTreeQuery>();
        _mockUnitTreeMapper = new Mock<IUnitTreeMapper>();
        _mockMedicAttachmentService = new Mock<IMedicAttachmentService>();

        _controller = new UnitsController(
            _mockAccountContext.Object,
            _mockUnitsContext.Object,
            _mockUnitsService.Object,
            mockAssignmentService.Object,
            mockNotificationsService.Object,
            mockLogger.Object,
            _mockGetUnitTreeQuery.Object,
            _mockUnitTreeMapper.Object,
            _mockMedicAttachmentService.Object
        );
    }

    [Fact]
    public async Task DeleteUnit_Should_Sever_Medic_Attachment_For_Attached_Accounts()
    {
        var troopId = ObjectId.GenerateNewId().ToString();
        var troop = new DomainUnit
        {
            Id = troopId,
            Name = "Troop Alpha",
            Members = []
        };
        var attachedAccount = new DomainAccount { Id = "rec", AttachedTroop = troopId };

        _mockUnitsContext.Setup(x => x.GetSingle(troopId)).Returns(troop);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns<Func<DomainAccount, bool>>(predicate => new List<DomainAccount> { attachedAccount }.Where(predicate));
        _mockMedicAttachmentService.Setup(x => x.SeverAttachment("rec", It.IsAny<string>())).ReturnsAsync(true);

        await _controller.DeleteUnit(troopId);

        _mockMedicAttachmentService.Verify(x => x.SeverAttachment("rec", It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public void Get_Should_Filter_Secondary_Units_With_AccountId()
    {
        var secondaryUnits = new List<DomainUnit>
        {
            new()
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = "Secondary Unit 1",
                Branch = UnitBranch.Secondary
            },
            new()
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = "Secondary Unit 2",
                Branch = UnitBranch.Secondary
            }
        };

        _mockUnitsService.Setup(x => x.GetSortedUnits(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate => secondaryUnits.Where(predicate));

        var result = _controller.Get("secondary", _accountId);

        _mockUnitsService.Verify(x => x.GetSortedUnits(It.IsAny<Func<DomainUnit, bool>>()), Times.Once);
        result.Should().NotBeNull();
    }

    [Fact]
    public void Get_Should_Filter_Secondary_Units_Without_AccountId()
    {
        var secondaryUnits = new List<DomainUnit>
        {
            new()
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = "Secondary Unit 1",
                Branch = UnitBranch.Secondary
            },
            new()
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = "Secondary Unit 2",
                Branch = UnitBranch.Secondary
            }
        };

        _mockUnitsService.Setup(x => x.GetSortedUnits(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate => secondaryUnits.Where(predicate));

        var result = _controller.Get("secondary");

        _mockUnitsService.Verify(x => x.GetSortedUnits(It.IsAny<Func<DomainUnit, bool>>()), Times.Once);
        result.Should().NotBeNull();
    }

    [Fact]
    public void GetUnitsChart_Should_Support_Secondary_Type()
    {
        var secondaryRoot = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Secondary Root",
            Shortname = "SEC",
            Branch = UnitBranch.Secondary,
            Parent = ObjectId.Empty.ToString(),
            PreferShortname = false
        };

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(secondaryRoot);

        _mockUnitsService.Setup(x => x.MapUnitMembers(It.IsAny<DomainUnit>())).Returns(new List<UnitMemberDto>());

        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit>());

        var result = _controller.GetUnitsChart("secondary");

        result.Should().NotBeNull();
        result.Id.Should().Be(secondaryRoot.Id);
        result.Name.Should().Be("Secondary Root");
    }

    [Fact]
    public async Task GetTree_Should_Include_Secondary_Nodes()
    {
        var combatTree = new DomainUnit { Name = "Combat Root", Branch = UnitBranch.Combat };
        var auxiliaryTree = new DomainUnit { Name = "Auxiliary Root", Branch = UnitBranch.Auxiliary };
        var secondaryTree = new DomainUnit { Name = "Secondary Root", Branch = UnitBranch.Secondary };

        var combatTreeNode = new UnitTreeNodeDto { Name = "Combat Node" };
        var auxiliaryTreeNode = new UnitTreeNodeDto { Name = "Auxiliary Node" };
        var secondaryTreeNode = new UnitTreeNodeDto { Name = "Secondary Node" };

        _mockGetUnitTreeQuery.Setup(x => x.ExecuteAsync(It.Is<GetUnitTreeQueryArgs>(args => args.UnitBranch == UnitBranch.Combat))).ReturnsAsync(combatTree);
        _mockGetUnitTreeQuery.Setup(x => x.ExecuteAsync(It.Is<GetUnitTreeQueryArgs>(args => args.UnitBranch == UnitBranch.Auxiliary)))
                             .ReturnsAsync(auxiliaryTree);
        _mockGetUnitTreeQuery.Setup(x => x.ExecuteAsync(It.Is<GetUnitTreeQueryArgs>(args => args.UnitBranch == UnitBranch.Secondary)))
                             .ReturnsAsync(secondaryTree);

        _mockUnitTreeMapper.Setup(x => x.MapUnitTree(combatTree)).Returns(combatTreeNode);
        _mockUnitTreeMapper.Setup(x => x.MapUnitTree(auxiliaryTree)).Returns(auxiliaryTreeNode);
        _mockUnitTreeMapper.Setup(x => x.MapUnitTree(secondaryTree)).Returns(secondaryTreeNode);

        var result = await _controller.GetTree();

        result.Should().NotBeNull();
        result.CombatNodes.Should().ContainSingle().Which.Should().Be(combatTreeNode);
        result.AuxiliaryNodes.Should().ContainSingle().Which.Should().Be(auxiliaryTreeNode);
        result.SecondaryNodes.Should().ContainSingle().Which.Should().Be(secondaryTreeNode);

        _mockGetUnitTreeQuery.Verify(x => x.ExecuteAsync(It.Is<GetUnitTreeQueryArgs>(args => args.UnitBranch == UnitBranch.Combat)), Times.Once);
        _mockGetUnitTreeQuery.Verify(x => x.ExecuteAsync(It.Is<GetUnitTreeQueryArgs>(args => args.UnitBranch == UnitBranch.Auxiliary)), Times.Once);
        _mockGetUnitTreeQuery.Verify(x => x.ExecuteAsync(It.Is<GetUnitTreeQueryArgs>(args => args.UnitBranch == UnitBranch.Secondary)), Times.Once);
    }
}
