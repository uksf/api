using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class NotificationPositionProducerTests
{
    [Theory]
    [InlineData("None", "Section Leader", NotificationChange.Unassigned, "You have been unassigned as a Section Leader in Air Troop, Sabre Squadron, UKSF")]
    [InlineData("Section Leader", null, NotificationChange.Assigned, "You have been assigned as a Section Leader in Air Troop, Sabre Squadron, UKSF")]
    public async Task Position_change_fills_atomic_values_and_keeps_the_message(string secondaryValue, string currentPosition, string action, string sentence)
    {
        var request = new DomainCommandRequest
        {
            Id = "req",
            Type = CommandRequestType.ChainOfCommandPosition,
            Recipient = "member",
            Value = "unit",
            SecondaryValue = secondaryValue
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
        var assignment = new Mock<IAssignmentService>();
        assignment.Setup(x => x.UnassignUnitChainOfCommandPosition("member", "unit")).ReturnsAsync(currentPosition);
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
            assignment.Object,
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

        sent.Single().Detail.Should().BeNull();
        sent.Single().Change.Position.Should().Be(action == NotificationChange.Assigned ? "Section Leader" : currentPosition);
        sent.Single().Change.PositionAction.Should().Be(action);
        sent.Single().Change.Unit.Should().Be("Air Troop, Sabre Squadron, UKSF");
        sent.Single().Message.Should().Be(sentence);
        NotificationEmail.Sentence(sent.Single()).Should().Be(sentence);
    }
}
