using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationEmailServiceTests
{
    [Fact]
    public async Task New_templates_pass_structured_fields_and_do_not_append_the_link()
    {
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("user1"))
        .Returns(
            new DomainAccount
            {
                Id = "user1",
                Email = "user@example.com",
                MembershipState = MembershipState.Member,
                Settings = new AccountSettings { NotificationsEmail = true, NotificationsTeamspeak = false }
            }
        );
        var conversion = new Mock<IObjectIdConversionService>();
        conversion.Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Returns<string>(x => x);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(true);
        var sentCompletion = new TaskCompletionSource<SendTemplatedEmailCommandArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var email = new Mock<ISendTemplatedEmailCommand>();
        email.Setup(x => x.ExecuteAsync(It.IsAny<SendTemplatedEmailCommandArgs>()))
             .Callback<SendTemplatedEmailCommandArgs>(a => sentCompletion.TrySetResult(a))
             .Returns(Task.CompletedTask);
        var hub = new Mock<IHubContext<NotificationHub, INotificationsClient>>();
        var subject = new NotificationsService(
            accounts.Object,
            new Mock<INotificationsContext>().Object,
            email.Object,
            hub.Object,
            new Mock<IHttpContextService>().Object,
            conversion.Object,
            new Mock<IEventBus>().Object,
            variables.Object,
            new Mock<IUksfLogger>().Object,
            Options.Create(new AppSettings { WebUrl = "https://uk-sf.co.uk", Emails = new AppSettings.EmailsConfig { UseNewTemplates = true } }),
            new PassThroughNotificationPrivacy()
        );

        subject.Add(
            new DomainNotification
            {
                Owner = "user1",
                Kind = NotificationKind.Membership,
                Actor = "Maj.Ashworth.R",
                Subject = "Tom Mercer",
                Message = "Tom Mercer's membership was reinstated by Maj.Ashworth.R",
                Link = "/personnel/discharges"
            }
        );

        var sent = await sentCompletion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sent.Should().NotBeNull();
        sent.Substitutions.Should().NotContainKey("message");
        sent.Substitutions["title"].Should().Be("Membership");
        sent.Substitutions["sentence"].Should().Contain("<b class=\"nm\">Maj.Ashworth.R</b>");
        sent.Substitutions["sentence"].Should().Contain("<b class=\"nm\">Tom Mercer</b>");
        sent.Substitutions["actionBlock"].Should().Contain("href=\"https://uk-sf.co.uk/personnel/discharges\"");
    }
}
