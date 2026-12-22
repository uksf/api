using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class NotificationProducerRequestTests
{
    [Fact]
    public async Task Override_sets_actor_subject_and_keeps_the_overriden_spelling()
    {
        var session = new DomainAccount { Id = "actor" };
        var request = new DomainCommandRequest
        {
            Id = "req",
            Type = CommandRequestType.Promotion,
            DisplayRecipient = "Pte.Mercer.T",
            Reviews = new Dictionary<string, ReviewState> { { "reviewer", ReviewState.Pending }, { "actor", ReviewState.Pending } }
        };
        var requests = new Mock<ICommandRequestContext>();
        requests.Setup(x => x.GetSingle("req")).Returns(request);
        var accounts = new Mock<IAccountService>();
        accounts.Setup(x => x.GetUserAccount()).Returns(session);
        var context = new Mock<IHttpContextService>();
        context.Setup(x => x.UserHasPermission(Permissions.Superadmin)).Returns(true);
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName(session)).Returns("Maj.Ashworth.R");
        DomainNotification sent = null;
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(n => sent = n);
        var subject = new CommandRequestsController(
            new Mock<ICommandRequestService>().Object,
            new Mock<ICommandRequestCompletionService>().Object,
            context.Object,
            new Mock<IUnitsContext>().Object,
            requests.Object,
            names.Object,
            notifications.Object,
            new Mock<IVariablesContext>().Object,
            accounts.Object,
            new Mock<IUksfLogger>().Object,
            new Mock<IAccountContext>().Object,
            new Mock<IRanksService>().Object,
            new Mock<ILoaService>().Object,
            new Mock<IChainOfCommandService>().Object,
            new Mock<IMedicAttachmentService>().Object
        );

        await subject.UpdateRequestReview("req", new UpdateCommandReviewRequest { Overriden = true, ReviewState = ReviewState.Approved });

        sent.Kind.Should().Be(NotificationKind.ReviewOverridden);
        sent.Actor.Should().Be("Maj.Ashworth.R");
        sent.Subject.Should().Be("Pte.Mercer.T");
        sent.Detail.Should().Be("a promotion request");
        sent.Message.Should().Be("Your review on a promotion request for Pte.Mercer.T was overriden by Maj.Ashworth.R");
    }

    [Fact]
    public async Task Deleted_loa_sets_subject_and_keeps_the_message()
    {
        var loa = new DomainLoa { Id = "loa", Recipient = "member" };
        var request = new DomainCommandRequest
        {
            Id = "req",
            Value = "loa",
            Requester = "member",
            DisplayRequester = "Pte.Mercer.T",
            Reviews = new Dictionary<string, ReviewState> { { "reviewer", ReviewState.Pending }, { "member", ReviewState.Pending } }
        };
        var loas = new Mock<ILoaContext>();
        loas.Setup(x => x.GetSingle("loa")).Returns(loa);
        var requests = new Mock<ICommandRequestContext>();
        requests.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainCommandRequest, bool>>())).Returns(request);
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("member")).Returns(new DomainAccount { Id = "member" });
        DomainNotification sent = null;
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(n => sent = n);
        var chain = new Mock<IChainOfCommandService>();
        chain.Setup(x => x.InContextChainOfCommand("member")).Returns(true);
        var subject = new LoaController(
            loas.Object,
            accounts.Object,
            requests.Object,
            new Mock<IDisplayNameService>().Object,
            notifications.Object,
            new Mock<IUksfLogger>().Object,
            new Mock<UKSF.Api.Queries.IGetPagedLoasQuery>().Object,
            new Mock<UKSF.Api.Mappers.ILoaMapper>().Object,
            chain.Object,
            new Mock<IHttpContextService>().Object
        );

        await subject.DeleteLoa("loa");

        sent.Kind.Should().Be(NotificationKind.ReviewNoLongerNeeded);
        sent.Subject.Should().Be("Pte.Mercer.T");
        sent.Detail.Should().Be("LOA");
        sent.Message.Should().Be("Your review for Pte.Mercer.T's LOA is no longer required as they deleted their LOA");
    }

    [Fact]
    public async Task Unit_removal_and_medic_attach_set_kind_and_keep_the_message()
    {
        var request = new DomainCommandRequest
        {
            Id = "req",
            Type = CommandRequestType.UnitRemoval,
            Recipient = "member",
            Value = "unit"
        };
        var requests = new Mock<ICommandRequestContext>();
        requests.Setup(x => x.GetSingle("req")).Returns(request);
        requests.Setup(x => x.FindAndUpdate(It.IsAny<Expression<Func<DomainCommandRequest, bool>>>(), It.IsAny<UpdateDefinition<DomainCommandRequest>>()))
                .ReturnsAsync(true);
        var commandRequests = new Mock<ICommandRequestService>();
        commandRequests.Setup(x => x.IsRequestApproved("req")).Returns(true);
        commandRequests.Setup(x => x.IsRequestApproved(request)).Returns(true);
        var unit = new DomainUnit { Id = "unit", Name = "Air Troop" };
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.GetSingle("unit")).Returns(unit);
        var unitsService = new Mock<IUnitsService>();
        unitsService.Setup(x => x.GetChainString(unit)).Returns("Air Troop, Sabre Squadron, UKSF");
        var hubClients = new Mock<ICommandRequestsClient>();
        hubClients.Setup(x => x.ReceiveRequestUpdate()).Returns(Task.CompletedTask);
        var hub = new Mock<IHubContext<CommandRequestsHub, ICommandRequestsClient>>();
        hub.Setup(x => x.Clients.All).Returns(hubClients.Object);
        var sent = new List<DomainNotification>();
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(sent.Add);
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName(It.IsAny<string>())).Returns("Maj.Ashworth.R");
        var subject = new CommandRequestCompletionService(
            new Mock<IDischargeContext>().Object,
            requests.Object,
            new Mock<IAccountContext>().Object,
            units.Object,
            commandRequests.Object,
            new Mock<IAssignmentService>().Object,
            new Mock<ILoaService>().Object,
            unitsService.Object,
            hub.Object,
            notifications.Object,
            new Mock<IHttpContextService>().Object,
            names.Object,
            new Mock<IUksfLogger>().Object,
            new Mock<IMedicAttachmentService>().Object
        );

        await subject.Resolve("req");

        sent.Single().Kind.Should().Be(NotificationKind.AssignmentChanged);
        sent.Single().Message.Should().Be("You have been removed from Air Troop, Sabre Squadron, UKSF");
        sent.Single().Detail.Should().BeNull();
        sent.Single().Change.Unit.Should().Be("Air Troop, Sabre Squadron, UKSF");
        sent.Single().Change.UnitAction.Should().Be(NotificationChange.Removed);
        NotificationEmail.Sentence(sent.Single()).Should().Be("You have been removed from Air Troop, Sabre Squadron, UKSF");
        unitsService.Verify(x => x.GetChainString(unit), Times.Once);

        sent.Clear();
        request.Type = CommandRequestType.MedicAttachment;
        request.Value = "troop";
        units.Setup(x => x.GetSingle("troop")).Returns(new DomainUnit { Name = "Air Troop" });
        await subject.Resolve("req");

        sent.Single().Kind.Should().Be(NotificationKind.MedicAttachment);
        sent.Single().Message.Should().Be("You have been attached as a medic to Air Troop");
        sent.Single().Detail.Should().BeNull();
        sent.Single().Change.Troop.Should().Be("Air Troop");
        sent.Single().Change.MedicAction.Should().Be(NotificationChange.Attached);
        sent.Single().Link.Should().Be("/units");
        NotificationEmail.Sentence(sent.Single()).Should().Be("You have been attached as a medic to Air Troop");

        sent.Clear();
        request.Type = CommandRequestType.ChainOfCommandPosition;
        request.Value = "";
        request.SecondaryValue = "None";
        await subject.Resolve("req");

        sent.Single().Kind.Should().Be(NotificationKind.AssignmentChanged);
        sent.Single().Message.Should().Be("You have been unassigned from all chain of command positions in all units");
        sent.Single().Change.PositionAction.Should().Be(NotificationChange.Cleared);
        NotificationEmail.Sentence(sent.Single()).Should().Be("You have been unassigned from all chain of command positions in all units");
    }

    [Fact]
    public async Task Reinstatement_personnel_notice_sets_membership_names_and_keeps_the_message()
    {
        var discharges = new Mock<IDischargeContext>();
        var collection = new DomainDischargeCollection
        {
            Id = "d1",
            AccountId = "member",
            Name = "Tom Mercer"
        };
        discharges.Setup(x => x.GetSingle("d1")).Returns(collection);
        discharges.Setup(x => x.Get()).Returns(new List<DomainDischargeCollection>());
        var accounts = new Mock<IAccountContext>();
        var assignment = new Mock<IAssignmentService>();
        assignment.Setup(x => x.UpdateUnitRankAndRole("member", "Basic Training Unit", "Trainee", "Recruit", "", "", "your membership was reinstated"))
                  .ReturnsAsync(new DomainNotification { Message = "You have been transferred" });
        var variables = new Mock<IVariablesContext>();
        variables.Setup(x => x.GetSingle("UNIT_ID_PERSONNEL")).Returns(new DomainVariableItem { Item = "personnel" });
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.GetSingle("personnel")).Returns(new DomainUnit { Members = new List<string> { "actor", "clerk" } });
        var http = new Mock<IHttpContextService>();
        http.Setup(x => x.GetUserId()).Returns("actor");
        http.Setup(x => x.GetUserDisplayName(true)).Returns("Maj.Ashworth.R");
        DomainNotification sent = null;
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.Is<DomainNotification>(n => n.Kind == NotificationKind.Membership))).Callback<DomainNotification>(n => sent = n);
        var subject = new DischargesController(
            discharges.Object,
            accounts.Object,
            units.Object,
            assignment.Object,
            new Mock<ICommandRequestService>().Object,
            notifications.Object,
            http.Object,
            variables.Object,
            new Mock<IUksfLogger>().Object
        );

        await subject.Reinstate("d1");

        sent.Kind.Should().Be(NotificationKind.Membership);
        sent.Actor.Should().Be("Maj.Ashworth.R");
        sent.Subject.Should().Be("Tom Mercer");
        sent.Message.Should().Be("Tom Mercer's membership was reinstated by actor");
    }
}
