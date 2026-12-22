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
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void DoesContextHaveReadPermission_WithViewerRole_ShouldRequireBothUnitAndRank(bool hasUnit, bool hasRank, bool expectedResult)
    {
        if (hasUnit)
        {
            GivenUserIsInChildUnit();
        }
        else
        {
            GivenUserIsNotInAnyUnit();
        }

        if (hasRank)
        {
            GivenUserHasRankPermission();
        }
        else
        {
            GivenUserLacksRankPermission();
        }

        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Units = [_unitId], Rank = "requiredRank" } }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().Be(expectedResult);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public void DoesContextHaveReadPermission_WithExpandToSubUnitsFlag_ShouldRespectFlagForViewers(bool expandToSubUnits, bool userInChild, bool expectedResult)
    {
        if (userInChild)
        {
            GivenUserIsInChildUnit();
        }
        else
        {
            GivenUserIsNotInAnyUnit();
        }

        GivenUserHasRankPermission();

        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission
                {
                    Units = [_unitId],
                    Rank = "requiredRank",
                    ExpandToSubUnits = expandToSubUnits
                }
            }
        };

        var result = _subject.CanContextView(metadata);

        result.Should().Be(expectedResult);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void DoesContextHaveWritePermission_WithExpandToSubUnitsFlag_ShouldRespectFlagForCollaborators(
        bool expandToSubUnits,
        bool userInParent,
        bool userInChild,
        bool expectedResult
    )
    {
        if (userInParent)
        {
            GivenUserIsInParentUnit();
        }

        if (userInChild)
        {
            GivenUserIsInChildUnit();
        }

        if (!userInParent && !userInChild)
        {
            GivenUserIsNotInAnyUnit();
        }

        GivenUserHasRankPermission();

        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions
            {
                Collaborators = new DocumentPermission
                {
                    Units = [_unitId],
                    Rank = "requiredRank",
                    ExpandToSubUnits = expandToSubUnits
                }
            }
        };

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().Be(expectedResult);
    }

    [Fact]
    public void DoesContextHaveReadPermission_WhenViewersOnlyListsOtherMember_ShouldReturnFalse()
    {
        var otherUserId = ObjectId.GenerateNewId().ToString();
        var metadata = new DomainDocumentMetadata { Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Members = [otherUserId] } } };

        var result = _subject.CanContextView(metadata);

        result.Should().BeFalse();
    }

    [Fact]
    public void DoesContextHaveWritePermission_WhenCollaboratorsOnlyListsOtherMember_ShouldReturnFalse()
    {
        var otherUserId = ObjectId.GenerateNewId().ToString();
        var metadata = new DomainDocumentMetadata
        {
            Permissions = new DocumentPermissions { Collaborators = new DocumentPermission { Members = [otherUserId] } }
        };

        var result = _subject.CanContextCollaborate(metadata);

        result.Should().BeFalse();
    }
}
