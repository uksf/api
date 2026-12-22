using System;
using System.Collections.Generic;
using System.Net.Mail;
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
using UKSF.Api.Core.Queries;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationEmailDeliveryTests
{
    private const string Hostile = "<img src=x onerror=\"alert('1')\">";
    private const string Encoded = "&lt;img src=x onerror=&quot;alert(&#39;1&#39;)&quot;&gt;";
    private const string NewStyleMarker = "United Kingdom Special Forces";
    private const string OldStyleMarker = "Copyright UKSF 2024";

    public static TheoryData<string> HostileFields => new(HostileNotifications().Keys);

    public static TheoryData<NotificationKind> Kinds => new(Enum.GetValues<NotificationKind>());

    [Theory]
    [MemberData(nameof(HostileFields))]
    public async Task New_notification_template_encodes_user_text(string field)
    {
        var body = await DeliverNotification(NewTemplates(), HostileNotifications()[field]);

        body.Should().Contain(NewStyleMarker).And.Contain(Encoded).And.NotContain("<img src=x");
    }

    [Fact]
    public async Task Old_notification_template_encodes_user_text_and_keeps_the_link()
    {
        var body = await DeliverNotification(new AppSettings(), new DomainNotification { Message = Hostile, Link = "/recruitment/1?a='&b" });

        body.Should().Contain(OldStyleMarker).And.Contain(Encoded).And.NotContain("<img src=x");
        body.Should().Contain("<br><a href='http://localhost:4200/recruitment/1?a=&#39;&amp;b'>http://localhost:4200/recruitment/1?a=&#39;&amp;b</a>");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Every_notification_kind_uses_the_old_style_by_default(NotificationKind kind)
    {
        var body = await DeliverNotification(
            new AppSettings(),
            new DomainNotification
            {
                Kind = kind,
                Actor = "Alice",
                Subject = "Bob",
                Message = "Plain message"
            }
        );

        body.Should().Contain(OldStyleMarker).And.Contain("Plain message").And.NotContain(NewStyleMarker);
    }

    [Theory]
    [InlineData("ResetPassword")]
    [InlineData("AccountConfirmation")]
    [InlineData("Notification")]
    public async Task Every_template_uses_the_old_style_until_the_gate_is_on(string template)
    {
        AppSettings[] gateOff =
        [
            new(), new() { Emails = null }, new() { Emails = new AppSettings.EmailsConfig { UseNewTemplates = false } }
        ];
        foreach (var settings in gateOff)
        {
            (await Deliver(settings, template)).Should().Contain(OldStyleMarker).And.NotContain(NewStyleMarker);
        }

        (await Deliver(NewTemplates(), template)).Should().Contain(NewStyleMarker).And.NotContain(OldStyleMarker);
    }

    private static AppSettings NewTemplates() => new() { Emails = new AppSettings.EmailsConfig { UseNewTemplates = true } };

    private static Dictionary<string, DomainNotification> HostileNotifications()
    {
        return new Dictionary<string, DomainNotification>
        {
            ["message"] = new() { Message = Hostile },
            ["quote"] = new() { Message = "Hi", Quote = Hostile },
            ["actor"] = new() { Kind = NotificationKind.NewReply, Actor = Hostile },
            ["subject"] = new()
            {
                Kind = NotificationKind.Application,
                Detail = "assigned",
                Subject = Hostile
            },
            ["detail"] = new()
            {
                Kind = NotificationKind.ReviewNeeded,
                Actor = "Alice",
                Detail = Hostile
            },
            ["position"] = Assignment(
                new NotificationChange
                {
                    PositionAction = NotificationChange.Assigned,
                    Position = Hostile,
                    Unit = "Air Troop"
                }
            ),
            ["position unit"] = Assignment(
                new NotificationChange
                {
                    PositionAction = NotificationChange.Assigned,
                    Position = "Leader",
                    Unit = Hostile
                }
            ),
            ["unit"] = Assignment(new NotificationChange { UnitAction = NotificationChange.Transferred, Unit = Hostile }),
            ["role"] = Assignment(new NotificationChange { RoleAction = NotificationChange.Assigned, Role = Hostile }),
            ["rank"] = Assignment(new NotificationChange { RankAction = NotificationChange.Promoted, Rank = Hostile }),
            ["reason"] = Assignment(
                new NotificationChange
                {
                    RankAction = NotificationChange.Promoted,
                    Rank = "Private",
                    Reason = Hostile
                }
            ),
            ["troop"] = Medic(new NotificationChange { MedicAction = NotificationChange.Attached, Troop = Hostile }),
            ["trigger"] = Medic(
                new NotificationChange
                {
                    MedicAction = NotificationChange.Removed,
                    Troop = "Air Troop",
                    Trigger = Hostile
                }
            )
        };
    }

    private static DomainNotification Assignment(NotificationChange change) => new() { Kind = NotificationKind.AssignmentChanged, Change = change };

    private static DomainNotification Medic(NotificationChange change) => new() { Kind = NotificationKind.MedicAttachment, Change = change };

    private static async Task<string> Deliver(AppSettings settings, string template)
    {
        var (command, sent) = EmailCommand(settings);
        await command.ExecuteAsync(new SendTemplatedEmailCommandArgs("user@example.com", "Subject", template, new Dictionary<string, string>()));
        return await sent;
    }

    private static async Task<string> DeliverNotification(AppSettings settings, DomainNotification notification)
    {
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("user"))
        .Returns(
            new DomainAccount
            {
                Id = "user",
                Email = "user@example.com",
                MembershipState = MembershipState.Member,
                Settings = new AccountSettings { NotificationsEmail = true, NotificationsTeamspeak = false }
            }
        );
        var conversion = new Mock<IObjectIdConversionService>();
        conversion.Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Returns<string>(text => text);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(true);
        var (command, sent) = EmailCommand(settings);
        var service = new NotificationsService(
            accounts.Object,
            Mock.Of<INotificationsContext>(),
            command,
            Mock.Of<IHubContext<NotificationHub, INotificationsClient>>(),
            Mock.Of<IHttpContextService>(),
            conversion.Object,
            Mock.Of<IEventBus>(),
            variables.Object,
            Mock.Of<IUksfLogger>(),
            Options.Create(settings),
            new PassThroughNotificationPrivacy()
        );

        notification.Owner = "user";
        service.Add(notification);
        return await sent.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static (SendTemplatedEmailCommand Command, Task<string> Sent) EmailCommand(AppSettings settings)
    {
        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var smtp = new Mock<ISmtpClientContext>();
        smtp.Setup(x => x.SendEmailAsync(It.IsAny<MailMessage>())).Callback<MailMessage>(mail => sent.TrySetResult(mail.Body)).Returns(Task.CompletedTask);
        return (new SendTemplatedEmailCommand(new GetEmailTemplateQuery(new FileContext(), Options.Create(settings)), smtp.Object), sent.Task);
    }
}
