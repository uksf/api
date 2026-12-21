using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Signalr.Hubs;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class StoredReplyNotificationAccessTests
{
    private const string Reply = "zx-stored-reply";
    private readonly DomainAccount _reader = new() { Id = "reader", MembershipState = MembershipState.Member };
    private readonly Mock<IHttpContextService> _httpContext = new();
    private readonly NotificationsService _subject;
    private bool _recruiter = true;

    public StoredReplyNotificationAccessTests()
    {
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("reader")).Returns(_reader);
        var stored = new List<DomainNotification>
        {
            new()
            {
                Owner = "reader",
                Kind = NotificationKind.NewReply,
                Actor = "zx-actor",
                Message = $"zx-actor replied to a comment:\n\"{Reply}\"",
                Quote = Reply,
                Link = "/recruitment/applicant"
            }
        };
        var notifications = new Mock<INotificationsContext>();
        notifications.Setup(x => x.Get(It.IsAny<Func<DomainNotification, bool>>()))
                     .Returns<Func<DomainNotification, bool>>(predicate => stored.Where(predicate).ToList());
        _httpContext.Setup(x => x.GetUserId()).Returns("reader");
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.IsRecruiter(It.IsAny<DomainAccount>())).Returns(() => _recruiter);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = "" });
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns([]);
        var permissions = new PermissionsService(
            Mock.Of<IRanksService>(),
            units.Object,
            Mock.Of<IChainOfCommandService>(),
            recruitment.Object,
            variables.Object
        );
        _subject = new NotificationsService(
            accounts.Object,
            notifications.Object,
            Mock.Of<ISendTemplatedEmailCommand>(),
            Mock.Of<IHubContext<NotificationHub, INotificationsClient>>(),
            _httpContext.Object,
            Mock.Of<IObjectIdConversionService>(),
            Mock.Of<IEventBus>(),
            variables.Object,
            Mock.Of<IUksfLogger>(),
            Options.Create(new AppSettings()),
            new NotificationPrivacy(accounts.Object, permissions)
        );
    }

    [Fact]
    public void A_current_recipient_still_receives_the_stored_reply_without_its_comment_text()
    {
        var notification = _subject.GetNotificationsForContext().Single();

        (notification.Message, notification.Quote, notification.Link, notification.Actor).Should()
                                                                                         .Be(
                                                                                             ("zx-actor replied to a comment", null, "/recruitment/applicant",
                                                                                              "zx-actor")
                                                                                         );
    }

    [Fact]
    public void A_former_recruiter_retrieves_the_stored_reply_without_its_comment_text_or_link()
    {
        _recruiter = false;

        var notification = _subject.GetNotificationsForContext().Single();

        (notification.Message, notification.Quote, notification.Link, notification.Actor).Should().Be(("A comment was updated", null, null, null));
    }

    [Fact]
    public void A_discharged_admin_retrieves_the_stored_reply_without_its_comment_text_or_link()
    {
        _reader.Admin = true;
        _reader.MembershipState = MembershipState.Discharged;

        var notification = _subject.GetNotificationsForContext().Single();

        (notification.Message, notification.Quote, notification.Link, notification.Actor).Should().Be(("A comment was updated", null, null, null));
    }
}
