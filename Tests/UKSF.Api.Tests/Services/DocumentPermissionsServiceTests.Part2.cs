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
    [Fact]
    public void DoesContextHaveReadPermission_WithExpandToSubUnitsFalse_ShouldCheckOnlySelectedUnits()
    {
        _mockIUnitsService.Setup(x => x.HasMember(_unitId, _memberId)).Returns(true);
        _mockIUnitsService.Setup(x => x.AnyChildHasMember(_unitId, _memberId)).Returns(false);
        GivenUserHasRankPermission();

        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Units = [_unitId],
                    Rank = "requiredRank",
                    ExpandToSubUnits = false
                }
            }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
        _mockIUnitsService.Verify(x => x.HasMember(_unitId, _memberId), Times.Once);
        _mockIUnitsService.Verify(x => x.AnyChildHasMember(_unitId, _memberId), Times.Never);
    }

    [Fact]
    public void DoesContextHaveReadPermission_WithOnlyRankRequirement_ShouldGrantAccessBasedOnRank()
    {
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata { Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Rank = "requiredRank" } } };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveReadPermission_WithOnlyUnitRequirement_ShouldGrantAccessBasedOnUnit()
    {
        GivenUserIsInChildUnit();
        var metadata = new DomainDocumentMetadata { Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_unitId] } } };

        var result = _subject.CanContextView(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveWritePermission_WhenUserIsCollaborator_ShouldReturnTrue()
    {
        GivenUserIsInParentUnit();
        GivenUserHasRankPermission();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Collaborators = new DocumentPermission { Units = [_unitId], Rank = "requiredRank" } }
        };

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveWritePermission_WhenUserIsInCollaboratorUsersList_ShouldReturnTrue()
    {
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Collaborators = new DocumentPermission { Members = [_memberId] } }
        };

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveWritePermission_WhenUserIsOwner_ShouldReturnTrue()
    {
        var metadata = new DomainDocumentMetadata { Owner = _memberId };

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveWritePermission_WhenUserIsSuperadmin_ShouldReturnTrue()
    {
        _mockIHttpContextService.Setup(x => x.UserHasPermission(Permissions.Superadmin)).Returns(true);
        var metadata = new DomainDocumentMetadata();

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().BeTrue();
    }

    [Fact]
    public void DoesContextHaveWritePermission_WithExpandToSubUnitsFalse_ShouldCheckOnlySelectedUnits()
    {
        _mockIUnitsService.Setup(x => x.HasMember(_unitId, _memberId)).Returns(true);
        _mockIUnitsService.Setup(x => x.AnyParentHasMember(_unitId, _memberId)).Returns(false);
        _mockIUnitsService.Setup(x => x.AnyChildHasMember(_unitId, _memberId)).Returns(false);
        GivenUserHasRankPermission();

        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Collaborators = new DocumentPermission
                {
                    Units = [_unitId],
                    Rank = "requiredRank",
                    ExpandToSubUnits = false
                }
            }
        };

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().BeTrue();
        _mockIUnitsService.Verify(x => x.HasMember(_unitId, _memberId), Times.Once);
        _mockIUnitsService.Verify(x => x.AnyParentHasMember(_unitId, _memberId), Times.Never);
        _mockIUnitsService.Verify(x => x.AnyChildHasMember(_unitId, _memberId), Times.Never);
    }

    [Fact]
    public void GetEffectivePermissions_ShouldIncludeExpandToSubUnitsFlag()
    {
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Units = [_unitId],
                    Rank = "testRank",
                    ExpandToSubUnits = false
                },
                Collaborators = new DocumentPermission { Units = [_childUnitId], ExpandToSubUnits = true }
            }
        };

        var result = _subject.GetEffectivePermissions(metadata);

        result.Viewers.ExpandToSubUnits.Should().BeFalse();
        result.Collaborators.ExpandToSubUnits.Should().BeTrue();
    }

    [Fact]
    public void GetEffectivePermissions_WithInheritedPermissions_ShouldMergeCorrectly()
    {
        var parentFolder = new DomainDocumentFolderMetadata
        {
            Id = "parent",
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission { Units = [_parentUnitId], Rank = "parentRank" },
                Collaborators = new DocumentPermission { Units = [_parentUnitId] }
            }
        };

        var childFolder = new DomainDocumentFolderMetadata
        {
            Id = "child",
            Parent = "parent",
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_childUnitId] } }
        };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle("parent")).Returns(parentFolder);

        var result = _subject.GetEffectivePermissions(childFolder);

        result.Viewers.Units.Should().BeEquivalentTo(_childUnitId);
        result.Viewers.Rank.Should().Be("");
        result.Collaborators.Units.Should().BeEquivalentTo(_parentUnitId);
        result.Collaborators.Rank.Should().Be("");
    }

    [Fact]
    public void GetEffectivePermissions_WithInheritedUserPermissions_ShouldInheritUsersCorrectly()
    {
        var otherUserId = ObjectId.GenerateNewId().ToString();
        var parentFolder = new DomainDocumentFolderMetadata
        {
            Id = "parent",
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Members = [_memberId],
                    Units = [_parentUnitId],
                    Rank = "parentRank"
                },
                Collaborators = new DocumentPermission { Members = [otherUserId], Units = [_parentUnitId] }
            }
        };

        var childFolder = new DomainDocumentFolderMetadata
        {
            Id = "child",
            Parent = "parent",
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_childUnitId] } }
        };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle("parent")).Returns(parentFolder);

        var result = _subject.GetEffectivePermissions(childFolder);

        result.Viewers.Units.Should().BeEquivalentTo(_childUnitId);
        result.Viewers.Members.Should().BeEmpty();
        result.Viewers.Rank.Should().Be("");
        result.Collaborators.Units.Should().BeEquivalentTo(_parentUnitId);
        result.Collaborators.Members.Should().BeEquivalentTo(otherUserId);
        result.Collaborators.Rank.Should().Be("");
    }

    [Fact]
    public void GetEffectivePermissions_WithNoLocalPermissions_ShouldInheritFromParent()
    {
        var parentFolder = new DomainDocumentFolderMetadata
        {
            Id = "parent",
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission { Units = [_parentUnitId], Rank = "parentRank" },
                Collaborators = new DocumentPermission { Units = [_childUnitId], Rank = "collaboratorRank" }
            }
        };

        var childFolder = new DomainDocumentFolderMetadata
        {
            Id = "child",
            Parent = "parent",
            Permissions = new DocumentPermissions()
        };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle("parent")).Returns(parentFolder);

        var result = _subject.GetEffectivePermissions(childFolder);

        result.Viewers.Units.Should().BeEquivalentTo(_parentUnitId);
        result.Viewers.Rank.Should().Be("parentRank");
        result.Collaborators.Units.Should().BeEquivalentTo(_childUnitId);
        result.Collaborators.Rank.Should().Be("collaboratorRank");
    }
}
