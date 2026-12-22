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
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public partial class CommandRequestsControllerTests
{
    [Fact]
    public async Task CreateRequestRank_Should_Create_Promotion_Request()
    {
        var request = CreateRankRequest();
        var recipient = new DomainAccount { Id = _recipientId, Rank = "Private" };

        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);
        _mockRanksService.Setup(x => x.IsSuperior(request.Value, recipient.Rank)).Returns(true);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestRank(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.Promotion && r.DisplayValue == request.Value && r.DisplayFrom == recipient.Rank),
                It.IsAny<ChainOfCommandMode>()
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestRank_Should_Create_Demotion_Request()
    {
        var request = CreateRankRequest();
        var recipient = new DomainAccount { Id = _recipientId, Rank = "Sergeant" };

        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);
        _mockRanksService.Setup(x => x.IsSuperior(request.Value, recipient.Rank)).Returns(false);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestRank(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.Demotion && r.DisplayValue == request.Value && r.DisplayFrom == recipient.Rank),
                It.IsAny<ChainOfCommandMode>()
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestRank_Should_Throw_When_Ranks_Are_Equal()
    {
        var request = CreateRankRequest();
        var recipient = new DomainAccount { Id = _recipientId, Rank = request.Value };

        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);

        var exception = await Assert.ThrowsAsync<BadRequestException>(() => _subject.CreateRequestRank(request));
        exception.Message.Should().Be("Ranks are equal");
    }

    [Fact]
    public async Task CreateRequestDischarge_Should_Create_Discharge_Request()
    {
        var request = CreateDischargeRequest();
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestDischarge(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.Discharge && r.DisplayValue == "Discharged" && r.DisplayFrom == "Member"),
                ChainOfCommandMode.Commander_And_Personnel
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestIndividualRole_Should_Create_Individual_Role_Request()
    {
        var request = CreateIndividualRoleRequest();
        var recipient = new DomainAccount { Id = _recipientId, RoleAssignment = "Current Role" };

        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestIndividualRole(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.Role &&
                                                 r.Recipient == request.Recipient &&
                                                 r.Value == request.Value &&
                                                 r.DisplayFrom == recipient.RoleAssignment
                ),
                ChainOfCommandMode.Next_Commander
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestReinstateMember_Should_Create_Reinstate_Request()
    {
        var request = CreateReinstateRequest();
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestReinstateMember(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.ReinstateMember && r.DisplayValue == "Member" && r.DisplayFrom == "Discharged"),
                ChainOfCommandMode.Personnel
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestMedicAttachment_WhenRecipientNotSfmMember_ThrowsBadRequestException()
    {
        var recipientId = ObjectId.GenerateNewId().ToString();
        var sfmUnitId = "sfm";
        var sfmUnit = new DomainUnit
        {
            Id = sfmUnitId,
            Name = "SFM",
            Members = new List<string>()
        };
        _mockVariablesContext.Setup(x => x.GetSingle("UNIT_ID_SFM")).Returns(new DomainVariableItem { Item = sfmUnitId });
        _mockUnitsContext.Setup(x => x.GetSingle(sfmUnitId)).Returns(sfmUnit);

        var request = new CreateMedicAttachmentRequest
        {
            Recipient = recipientId,
            TroopId = _unitId,
            Reason = "Test"
        };

        var act = async () => await _subject.CreateRequestMedicAttachment(request);
        var exception = await act.Should().ThrowAsync<BadRequestException>();
        exception.Which.Message.Should().Be("Recipient must be an SFM member to receive a medic attachment");
    }

    [Fact]
    public async Task CreateRequestMedicAttachment_WhenSfmMemberWithValidTroop_CallsAddWithReviewers()
    {
        var recipientId = ObjectId.GenerateNewId().ToString();
        var troopId = ObjectId.GenerateNewId().ToString();
        var sfmUnitId = "sfm";
        var sfmUnit = new DomainUnit
        {
            Id = sfmUnitId,
            Name = "SFM",
            Members = new List<string> { recipientId }
        };
        var recipient = new DomainAccount { Id = recipientId, AttachedTroop = null };
        var troop = new DomainUnit { Id = troopId, Name = "Troop Alpha" };
        var reviewers = new HashSet<string> { ObjectId.GenerateNewId().ToString() };

        _mockVariablesContext.Setup(x => x.GetSingle("UNIT_ID_SFM")).Returns(new DomainVariableItem { Item = sfmUnitId });
        _mockUnitsContext.Setup(x => x.GetSingle(sfmUnitId)).Returns(sfmUnit);
        _mockAccountContext.Setup(x => x.GetSingle(recipientId)).Returns(recipient);
        _mockUnitsContext.Setup(x => x.GetSingle(troopId)).Returns(troop);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);
        _mockMedicAttachmentService.Setup(x => x.ResolveAttachmentReviewers(recipient, troopId, null)).Returns(reviewers);

        var request = new CreateMedicAttachmentRequest
        {
            Recipient = recipientId,
            TroopId = troopId,
            Reason = "Attach medic"
        };

        await _subject.CreateRequestMedicAttachment(request);

        _mockCommandRequestService.Verify(x => x.Add(It.IsAny<DomainCommandRequest>(), It.IsAny<HashSet<string>>()), Times.Once);
    }
}
