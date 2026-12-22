using System;
using System.IO;
using System.Net.Mail;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.Core;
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
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class ReplyEmailAccessTests
{
    private const string Reply = "zx-reply-text";
    private const string Actor = "zx-actor";
    private const string Link = "/recruitment/zx-applicant";
    private readonly Mock<INotificationsContext> _notifications = new();
    private readonly TaskCompletionSource<string> _sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _recruiter = true;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_current_recipient_is_emailed_the_reply_notice_without_the_reply_text(bool newTemplates)
    {
        var body = await SendReply(newTemplates);

        body.Should().Contain(Actor).And.Contain("replied to a comment").And.Contain(Link).And.NotContain(Reply);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_former_recipient_is_emailed_no_reply_text_name_or_link(bool newTemplates)
    {
        _recruiter = false;

        var body = await SendReply(newTemplates);

        body.Should().Contain("A comment was updated").And.NotContain(Reply).And.NotContain(Actor).And.NotContain(Link);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_recipient_who_loses_access_while_the_reply_is_stored_is_emailed_no_reply_text_name_or_link(bool newTemplates)
    {
        _notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback(() => _recruiter = false).Returns(Task.CompletedTask);

        var body = await SendReply(newTemplates);

        body.Should().Contain("A comment was updated").And.NotContain(Reply).And.NotContain(Actor).And.NotContain(Link);
    }

    [Fact]
    public void The_shipped_configuration_leaves_the_new_templates_off()
    {
        var configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();

        var settings = configuration.GetRequiredSection(nameof(AppSettings)).Get<AppSettings>();

        settings.Environment.Should().Be("Development");
        settings.Emails.UseNewTemplates.Should().BeFalse();
    }

    private async Task<string> SendReply(bool newTemplates)
    {
        var account = new DomainAccount
        {
            Id = "reader",
            Email = "reader@example.com",
            MembershipState = MembershipState.Member,
            Settings = new AccountSettings { NotificationsEmail = true, NotificationsTeamspeak = false }
        };
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("reader")).Returns(account);
        var permissions = new Mock<IPermissionsService>();
        permissions.Setup(x => x.GrantPermissions(account)).Returns(() => _recruiter ? [Permissions.Recruiter] : [Permissions.Member]);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(true);
        var conversion = new Mock<IObjectIdConversionService>();
        conversion.Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Returns<string>(text => text);
        var smtp = new Mock<ISmtpClientContext>();
        smtp.Setup(x => x.SendEmailAsync(It.IsAny<MailMessage>())).Callback<MailMessage>(mail => _sent.TrySetResult(mail.Body)).Returns(Task.CompletedTask);
        var settings = Options.Create(
            new AppSettings { WebUrl = "https://uk-sf.co.uk", Emails = new AppSettings.EmailsConfig { UseNewTemplates = newTemplates } }
        );
        var service = new NotificationsService(
            accounts.Object,
            _notifications.Object,
            new SendTemplatedEmailCommand(new GetEmailTemplateQuery(new FileContext(), settings), smtp.Object),
            Mock.Of<IHubContext<NotificationHub, INotificationsClient>>(),
            Mock.Of<IHttpContextService>(),
            conversion.Object,
            Mock.Of<IEventBus>(),
            variables.Object,
            Mock.Of<IUksfLogger>(),
            settings,
            new NotificationPrivacy(accounts.Object, permissions.Object)
        );

        service.Add(
            new DomainNotification
            {
                Owner = "reader",
                Kind = NotificationKind.NewReply,
                Actor = Actor,
                Message = $"{Actor} replied to a comment:\n\"{Reply}\"",
                Quote = Reply,
                Link = Link
            }
        );
        return await _sent.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
