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
    public async Task Resolve_WhenTransfer_AndRejected_ShouldOnlyArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Transfer);
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockAssignmentService.Verify(
            x => x.UpdateUnitRankAndRole(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()
            ),
            Times.Never
        );
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenUnitRemoval_AndApproved_ShouldUnassignUnitAndNotify()
    {
        var id = "request-1";
        var unitId = "unit-1";
        var request = CreateRequest(id, CommandRequestType.UnitRemoval, recipient: "account-1", value: unitId, reason: "Restructuring");
        SetupApproved(id, request);
        var unit = new DomainUnit { Id = unitId, Name = "3 Section" };
        _mockUnitsContext.Setup(x => x.GetSingle(unitId)).Returns(unit);
        _mockUnitsService.Setup(x => x.GetChainString(unit)).Returns("3 Section");

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UnassignUnit("account-1", unitId), Times.Once);
        _mockNotificationsService.Verify(
            x => x.Add(
                It.Is<DomainNotification>(n => n.Owner == "account-1" && n.Message == "You have been removed from 3 Section" && n.Icon == Icons.Demotion)
            ),
            Times.Once
        );
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("approved"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenUnitRemoval_AndRejected_ShouldOnlyArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.UnitRemoval);
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockAssignmentService.Verify(x => x.UnassignUnit(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenReinstate_AndApproved_ShouldSetReinstatedAndMemberAndAssignToBtu()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.ReinstateMember, recipient: "account-1", reason: "Returned");
        SetupApproved(id, request);
        var dischargeCollection = new DomainDischargeCollection
        {
            Id = "dc-1",
            AccountId = "account-1",
            Name = "Smith.J"
        };
        _mockDischargeContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainDischargeCollection, bool>>())).Returns(dischargeCollection);
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("admin-1");
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole(
                                         "account-1",
                                         "Basic Training Unit",
                                         "Trainee",
                                         "Recruit",
                                         "",
                                         "",
                                         "your membership was reinstated"
                                     )
                              )
                              .ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockDischargeContext.Verify(x => x.Update("dc-1", It.IsAny<Expression<Func<DomainDischargeCollection, bool>>>(), true), Times.Once);
        _mockAccountContext.Verify(
            x => x.Update("account-1", It.IsAny<Expression<Func<DomainAccount, MembershipState>>>(), MembershipState.Member),
            Times.Once
        );
        _mockAssignmentService.Verify(
            x => x.UpdateUnitRankAndRole("account-1", "Basic Training Unit", "Trainee", "Recruit", "", "", "your membership was reinstated"),
            Times.Once
        );
        _mockNotificationsService.Verify(x => x.Add(notification), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("approved") && s.Contains("Reinstate"))), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("reinstated") && s.Contains("Smith.J"))), Times.Never);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenReinstate_AndRejected_ShouldOnlyArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.ReinstateMember);
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockDischargeContext.Verify(
            x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDischargeCollection, bool>>>(), It.IsAny<bool>()),
            Times.Never
        );
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenApproved_EmitsSingleAuditLineWithFinaliserAndContext()
    {
        var id = "request-1";
        var request = new DomainCommandRequest
        {
            Id = id,
            Type = CommandRequestType.Loa,
            Value = "loa-1",
            DisplayRecipient = "Cpl Bridg",
            DisplayFrom = "2026-05-15",
            DisplayValue = "2026-05-22",
            Reason = "holiday",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved } }
        };
        SetupApproved(id, request);
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("r1");
        _mockDisplayNameService.Setup(x => x.GetDisplayName("r1")).Returns("Sgt Finaliser");

        await _subject.Resolve(id);

        _mockLogger.Verify(
            x => x.LogAudit(
                It.Is<string>(s => s.Contains("approved") &&
                                   s.Contains("Loa") &&
                                   s.Contains("Cpl Bridg") &&
                                   !s.Contains("holiday") &&
                                   s.Contains("Sgt Finaliser") &&
                                   !s.Contains("[overridden")
                )
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task Resolve_WhenOverriddenApproved_EmitsSingleAuditLineWithOverrideSuffixAndOverrideActor()
    {
        var id = "request-1";
        var request = new DomainCommandRequest
        {
            Id = id,
            Type = CommandRequestType.Loa,
            Value = "loa-1",
            DisplayRecipient = "Cpl Bridg",
            DisplayFrom = "2026-05-15",
            DisplayValue = "2026-05-22",
            Reason = "holiday",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Pending } },
            OverriddenState = ReviewState.Approved,
            OverriddenBy = "admin1"
        };
        SetupApproved(id, request);
        _mockDisplayNameService.Setup(x => x.GetDisplayName("admin1")).Returns("Cpl Override");

        await _subject.Resolve(id);

        _mockLogger.Verify(
            x => x.LogAudit(It.Is<string>(s => s.Contains("overridden to approved by") && s.Contains("Cpl Override") && !s.Contains("admin1"))),
            Times.Once
        );
    }

    [Fact]
    public async Task Resolve_WhenRejected_AuditNamesActor()
    {
        var id = "request-1";
        var request = new DomainCommandRequest
        {
            Id = id,
            Type = CommandRequestType.Loa,
            Value = "loa-1",
            DisplayRecipient = "Cpl Bridg",
            DisplayFrom = "2026-05-15",
            DisplayValue = "2026-05-22",
            Reason = "holiday",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Rejected } }
        };
        SetupRejected(id, request);
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("r1");
        _mockDisplayNameService.Setup(x => x.GetDisplayName("r1")).Returns("Sgt Finaliser");

        await _subject.Resolve(id);

        _mockLogger.Verify(
            x => x.LogAudit(It.Is<string>(s => s.Contains("rejected") && s.Contains("Sgt Finaliser") && !s.Contains("holiday") && !s.Contains("[overridden"))),
            Times.Once
        );
    }

    [Fact]
    public async Task Resolve_WhenOverriddenReset_ToPending_EmitsAuditWithoutOverrideSuffix()
    {
        var id = "request-1";
        var request = new DomainCommandRequest
        {
            Id = id,
            Type = CommandRequestType.Loa,
            Value = "loa-1",
            DisplayRecipient = "Cpl Bridg",
            DisplayFrom = "2026-05-15",
            DisplayValue = "2026-05-22",
            Reason = "holiday",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved } },
            OverriddenState = ReviewState.Pending,
            OverriddenBy = null
        };
        SetupApproved(id, request);
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("r1");
        _mockDisplayNameService.Setup(x => x.GetDisplayName("r1")).Returns("Sgt Finaliser");

        await _subject.Resolve(id);

        _mockLogger.Verify(
            x => x.LogAudit(It.Is<string>(s => s.Contains("approved") && s.Contains("Sgt Finaliser") && !s.Contains("[overridden"))),
            Times.Once
        );
    }
}
