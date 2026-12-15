using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class CommandRequestCompletionServiceTests
{
    [Fact]
    public async Task Resolve_Reinstate_DoesNotEmitLegacyMembershipReinstatedAuditLine()
    {
        var id = "request-1";
        var request = new DomainCommandRequest
        {
            Id = id,
            Type = CommandRequestType.ReinstateMember,
            DisplayRecipient = "Mr Carter",
            DisplayFrom = "Discharged",
            DisplayValue = "BTU Recruit",
            Reason = "returning",
            Recipient = "acc1",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved } }
        };
        SetupApproved(id, request);
        _mockDischargeContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainDischargeCollection, bool>>()))
                             .Returns(
                                 new DomainDischargeCollection
                                 {
                                     Id = "d1",
                                     AccountId = "acc1",
                                     Name = "Carter.M"
                                 }
                             );
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("admin1");

        await _subject.Resolve(id);

        _mockLogger.Verify(
            x => x.LogAudit(It.Is<string>(s => s.Contains("reinstated") && s.Contains("Carter.M's membership")), It.IsAny<string>()),
            Times.Never
        );
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("approved") && s.Contains("Reinstate"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenMedicAttachment_AndApproved_WithTroop_ShouldUpdateAttachedTroopAndNotify()
    {
        var id = "r";
        var request = CreateRequest(id, CommandRequestType.MedicAttachment, recipient: "rec", value: "troop");
        SetupApproved(id, request);
        _mockAccountContext.Setup(x => x.GetSingle("rec")).Returns(new DomainAccount { Id = "rec" });
        _mockUnitsContext.Setup(x => x.GetSingle("troop"))
        .Returns(
            new DomainUnit
            {
                Id = "troop",
                Name = "3 Troop",
                ChainOfCommand = new()
            }
        );

        await _subject.Resolve(id);

        _mockAccountContext.Verify(x => x.Update("rec", It.IsAny<Expression<Func<DomainAccount, string>>>(), "troop"), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenMedicAttachment_AndApproved_WithEmptyValue_ShouldCallSeverAttachment()
    {
        var id = "r";
        var request = CreateRequest(id, CommandRequestType.MedicAttachment, recipient: "rec", value: "");
        SetupApproved(id, request);
        _mockMedicAttachmentService.Setup(x => x.SeverAttachment("rec", It.IsAny<string>())).ReturnsAsync(true);

        await _subject.Resolve(id);

        _mockMedicAttachmentService.Verify(x => x.SeverAttachment("rec", It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenLoa_AndApproved_ValidDates_ShouldFormatAsDdMmmYyyy()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Loa, value: "loa-1", displayFrom: "2025-12-25", displayValue: "2026-01-05");
        SetupApproved(id, request);

        await _subject.Resolve(id);

        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("25 Dec 2025") && s.Contains("05 Jan 2026"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenLoa_AndApproved_InvalidDateStrings_ShouldReturnOriginalStrings()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Loa, value: "loa-1", displayFrom: "not-a-date", displayValue: "also-not-a-date");
        SetupApproved(id, request);

        await _subject.Resolve(id);

        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("not-a-date") && s.Contains("also-not-a-date"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_ShouldAlwaysCallReceiveRequestUpdate_WhenApproved()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Loa, value: "loa-1");
        SetupApproved(id, request);

        await _subject.Resolve(id);

        _mockHubClients.Verify(x => x.ReceiveRequestUpdate(), Times.Once);
    }

    [Fact]
    public async Task Resolve_ShouldAlwaysCallReceiveRequestUpdate_WhenRejected()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Loa, value: "loa-1");
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockHubClients.Verify(x => x.ReceiveRequestUpdate(), Times.Once);
    }

    private static DomainCommandRequest CreateRequest(
        string id,
        string type,
        string recipient = "recipient-1",
        string value = "",
        string secondaryValue = "",
        string reason = "",
        string displayRecipient = "Display Recipient",
        string displayFrom = "Display From",
        string displayValue = "Display Value",
        string displayRequester = "Display Requester"
    )
    {
        return new DomainCommandRequest
        {
            Id = id,
            Type = type,
            Recipient = recipient,
            Value = value,
            SecondaryValue = secondaryValue,
            Reason = reason,
            DisplayRecipient = displayRecipient,
            DisplayFrom = displayFrom,
            DisplayValue = displayValue,
            DisplayRequester = displayRequester
        };
    }

    private void SetupApproved(string id, DomainCommandRequest request)
    {
        _mockCommandRequestService.Setup(x => x.IsRequestApproved(id)).Returns(true);
        _mockCommandRequestService.Setup(x => x.IsRequestRejected(id)).Returns(false);
        _mockCommandRequestContext.Setup(x => x.GetSingle(id)).Returns(request);
    }

    private void SetupRejected(string id, DomainCommandRequest request)
    {
        _mockCommandRequestService.Setup(x => x.IsRequestApproved(id)).Returns(false);
        _mockCommandRequestService.Setup(x => x.IsRequestRejected(id)).Returns(true);
        _mockCommandRequestContext.Setup(x => x.GetSingle(id)).Returns(request);
    }

    private void SetupAccountForRank(string accountId, string currentRank, string currentRole)
    {
        _mockAccountContext.Setup(x => x.GetSingle(accountId))
        .Returns(
            new DomainAccount
            {
                Id = accountId,
                Rank = currentRank,
                RoleAssignment = currentRole
            }
        );
    }
}
