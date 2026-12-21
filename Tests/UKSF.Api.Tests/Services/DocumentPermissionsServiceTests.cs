using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class DocumentPermissionsServiceTests
{
    private readonly string _childUnitId = ObjectId.GenerateNewId().ToString();
    private readonly string _memberId = ObjectId.GenerateNewId().ToString();
    private readonly Mock<IDocumentFolderMetadataContext> _mockDocumentFolderMetadataContext = new();
    private readonly Mock<IAccountService> _mockIAccountService = new();
    private readonly Mock<IHttpContextService> _mockIHttpContextService = new();
    private readonly Mock<IRanksService> _mockIRanksService = new();
    private readonly Mock<IUnitsService> _mockIUnitsService = new();
    private readonly string _parentUnitId = ObjectId.GenerateNewId().ToString();
    private readonly DocumentPermissionsService _subject;
    private readonly string _unitId = ObjectId.GenerateNewId().ToString();

    public DocumentPermissionsServiceTests()
    {
        _mockIHttpContextService.Setup(x => x.GetUserId()).Returns(_memberId);
        _mockIHttpContextService.Setup(x => x.UserHasPermission(Permissions.Superadmin)).Returns(false);
        _mockIAccountService.Setup(x => x.GetUserAccount()).Returns(new DomainAccount { Rank = "userRank" });

        _subject = new DocumentPermissionsService(
            _mockIHttpContextService.Object,
            _mockIUnitsService.Object,
            _mockIRanksService.Object,
            _mockIAccountService.Object,
            _mockDocumentFolderMetadataContext.Object
        );
    }

    private void GivenUserIsInChildUnit()
    {
        _mockIUnitsService.Setup(x => x.AnyChildHasMember(_unitId, _memberId)).Returns(true);
        _mockIUnitsService.Setup(x => x.AnyParentHasMember(_unitId, _memberId)).Returns(false);
        _mockIUnitsService.Setup(x => x.HasMember(_unitId, _memberId)).Returns(false);
    }

    private void GivenUserIsInParentUnit()
    {
        _mockIUnitsService.Setup(x => x.AnyParentHasMember(_unitId, _memberId)).Returns(true);
        _mockIUnitsService.Setup(x => x.AnyChildHasMember(_unitId, _memberId)).Returns(false);
        _mockIUnitsService.Setup(x => x.HasMember(_unitId, _memberId)).Returns(false);
    }

    private void GivenUserIsNotInAnyUnit()
    {
        _mockIUnitsService.Setup(x => x.AnyChildHasMember(_unitId, _memberId)).Returns(false);
        _mockIUnitsService.Setup(x => x.AnyParentHasMember(_unitId, _memberId)).Returns(false);
        _mockIUnitsService.Setup(x => x.HasMember(_unitId, _memberId)).Returns(false);
    }

    private void GivenUserHasRankPermission()
    {
        _mockIRanksService.Setup(x => x.IsSuperiorOrEqual("userRank", "requiredRank")).Returns(true);
    }

    private void GivenUserLacksRankPermission()
    {
        _mockIRanksService.Setup(x => x.IsSuperiorOrEqual("userRank", "requiredRank")).Returns(false);
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenOnlyUsersListSpecified_ShouldWorkCorrectly()
    {
        var metadata = new DomainDocumentMetadata { Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Members = [_memberId] } } };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserIsCollaborator_ShouldReturnTrue()
    {
        GivenUserIsInParentUnit();
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Collaborators = new DocumentPermission { Units = [_unitId], Rank = "requiredRank" } }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserIsInUsersList_ShouldReturnTrue()
    {
        var metadata = new DomainDocumentMetadata { Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Members = [_memberId] } } };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserIsInUsersListButLacksUnitAndRank_ShouldReturnTrue()
    {
        GivenUserIsNotInAnyUnit();
        GivenUserLacksRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Members = [_memberId],
                    Units = [_unitId],
                    Rank = "requiredRank"
                }
            }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserIsOwner_ShouldReturnTrue()
    {
        var metadata = new DomainDocumentMetadata { Owner = _memberId };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserIsSuperadmin_ShouldReturnTrue()
    {
        _mockIHttpContextService.Setup(x => x.UserHasPermission(Permissions.Superadmin)).Returns(true);
        var metadata = new DomainDocumentMetadata();

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserIsViewer_ShouldReturnTrue()
    {
        GivenUserIsInChildUnit();
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_unitId], Rank = "requiredRank" } }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserLacksRankPermission_ShouldReturnFalse()
    {
        GivenUserIsInChildUnit();
        GivenUserLacksRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_unitId], Rank = "requiredRank" } }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeFalse();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserLacksUnitPermission_ShouldReturnFalse()
    {
        GivenUserIsNotInAnyUnit();
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_unitId], Rank = "requiredRank" } }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeFalse();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserNotInUsersListAndHasUnitButLacksRank_ShouldReturnFalse()
    {
        var otherUserId = ObjectId.GenerateNewId().ToString();
        GivenUserIsInChildUnit();
        GivenUserLacksRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Members = [otherUserId],
                    Units = [_unitId],
                    Rank = "requiredRank"
                }
            }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeFalse();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserNotInUsersListAndLacksUnitButHasRank_ShouldReturnFalse()
    {
        var otherUserId = ObjectId.GenerateNewId().ToString();
        GivenUserIsNotInAnyUnit();
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Members = [otherUserId],
                    Units = [_unitId],
                    Rank = "requiredRank"
                }
            }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeFalse();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenUserNotInUsersListButHasUnitAndRank_ShouldReturnTrue()
    {
        var otherUserId = ObjectId.GenerateNewId().ToString();
        GivenUserIsInChildUnit();
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Members = [otherUserId],
                    Units = [_unitId],
                    Rank = "requiredRank"
                }
            }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }
}
