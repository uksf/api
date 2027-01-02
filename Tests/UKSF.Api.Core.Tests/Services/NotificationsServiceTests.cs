using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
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
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationsServiceTests
{
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<INotificationsContext> _mockNotificationsContext = new();
    private readonly Mock<ISendTemplatedEmailCommand> _mockSendEmailCommand = new();
    private readonly Mock<IHubContext<NotificationHub, INotificationsClient>> _mockHub = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<IObjectIdConversionService> _mockObjectIdConversionService = new();
    private readonly Mock<IEventBus> _mockEventBus = new();
    private readonly Mock<IVariablesService> _mockVariablesService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly Mock<INotificationsClient> _mockClient = new();
    private readonly NotificationsService _subject;

    public NotificationsServiceTests()
    {
        Mock<IHubClients<INotificationsClient>> mockHubClients = new();
        _mockHub.Setup(x => x.Clients).Returns(mockHubClients.Object);
        mockHubClients.Setup(x => x.Group(It.IsAny<string>())).Returns(_mockClient.Object);

        _mockVariablesService.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(true);
        _mockObjectIdConversionService.Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Returns<string>(x => x);

        _subject = new NotificationsService(
            _mockAccountContext.Object,
            _mockNotificationsContext.Object,
            _mockSendEmailCommand.Object,
            _mockHub.Object,
            _mockHttpContextService.Object,
            _mockObjectIdConversionService.Object,
            _mockEventBus.Object,
            _mockVariablesService.Object,
            _mockLogger.Object,
            Options.Create(new AppSettings { WebUrl = "https://new.uk-sf.co.uk/" }),
            new PassThroughNotificationPrivacy()
        );
    }

    [Fact]
    public void Add_ShouldDoNothing_WhenNotificationIsNull()
    {
        _subject.Add(null);

        _mockNotificationsContext.Verify(x => x.Add(It.IsAny<DomainNotification>()), Times.Never);
    }

    [Fact]
    public async Task Add_ShouldPersistNotification_WhenValid()
    {
        var account = new DomainAccount
        {
            Id = "user1",
            MembershipState = MembershipState.Member,
            Settings = new AccountSettings { NotificationsEmail = false, NotificationsTeamspeak = false }
        };
        _mockAccountContext.Setup(x => x.GetSingle("user1")).Returns(account);
        var added = new TaskCompletionSource<DomainNotification>();
        _mockNotificationsContext.Setup(x => x.Add(It.IsAny<DomainNotification>()))
                                 .Callback<DomainNotification>(n => added.TrySetResult(n))
                                 .Returns(Task.CompletedTask);

        var notification = new DomainNotification { Owner = "user1", Message = "Test" };

        _subject.Add(notification);

        var saved = await added.Task.WaitAsync(TimeSpan.FromSeconds(5));
        saved.Should().BeSameAs(notification);
        saved.Owner.Should().Be("user1");
        saved.Message.Should().Be("Test");
    }

    [Fact]
    public async Task Add_ShouldLinkToConfiguredWebUrl_InEmailAndTeamspeak()
    {
        var account = new DomainAccount
        {
            Id = "user1",
            Email = "user@example.com",
            MembershipState = MembershipState.Member,
            TeamspeakIdentities = [7],
            Settings = new AccountSettings { NotificationsEmail = true, NotificationsTeamspeak = true }
        };
        _mockAccountContext.Setup(x => x.GetSingle("user1")).Returns(account);
        string emailMessage = null;
        _mockSendEmailCommand.Setup(x => x.ExecuteAsync(It.IsAny<SendTemplatedEmailCommandArgs>()))
                             .Callback<SendTemplatedEmailCommandArgs>(a => emailMessage = a.Substitutions["message"])
                             .Returns(Task.CompletedTask);
        var teamspeakSent = new TaskCompletionSource<string>();
        _mockEventBus.Setup(x => x.Send(It.IsAny<TeamspeakMessageEventData>(), It.IsAny<string>()))
                     .Callback<EventData, string>((data, _) => teamspeakSent.TrySetResult(((TeamspeakMessageEventData)data).Message));

        _subject.Add(
            new DomainNotification
            {
                Owner = "user1",
                Message = "Hi",
                Link = "/command/requests"
            }
        );

        var teamspeakMessage = await teamspeakSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        emailMessage.Should().Be("Hi<br><a href='https://new.uk-sf.co.uk/command/requests'>https://new.uk-sf.co.uk/command/requests</a>");
        teamspeakMessage.Should().Be("Hi\n[url]https://new.uk-sf.co.uk/command/requests[/url]");
    }

    [Fact]
    public async Task Add_ShouldNotPersist_WhenAccountNotFound()
    {
        var lookedUp = new TaskCompletionSource();
        _mockAccountContext.Setup(x => x.GetSingle("unknown")).Callback(() => lookedUp.TrySetResult()).Returns((DomainAccount)null);

        var notification = new DomainNotification { Owner = "unknown", Message = "Test" };

        _subject.Add(notification);

        await lookedUp.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _mockNotificationsContext.Verify(x => x.Add(It.IsAny<DomainNotification>()), Times.Never);
        _mockLogger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public void GetNotificationsForContext_ShouldReturnUserNotifications()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("user1");
        var notifications = new List<DomainNotification>
        {
            new()
            {
                Id = "n1",
                Owner = "user1",
                Message = "Test 1"
            },
            new()
            {
                Id = "n2",
                Owner = "user2",
                Message = "Test 2"
            }
        };
        _mockNotificationsContext.Setup(x => x.Get(It.IsAny<Func<DomainNotification, bool>>()))
                                 .Returns<Func<DomainNotification, bool>>(predicate => notifications.FindAll(new Predicate<DomainNotification>(predicate)));

        var result = _subject.GetNotificationsForContext();

        result.Should().ContainSingle().Which.Id.Should().Be("n1");
    }

    [Fact]
    public async Task MarkNotificationsAsRead_ShouldUpdateAndNotifyViaSignalR()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("user1");
        var ids = new List<string> { "n1", "n2" };
        Expression<Func<DomainNotification, bool>> capturedFilter = null;
        UpdateDefinition<DomainNotification> capturedUpdate = null;
        _mockNotificationsContext
            .Setup(x => x.UpdateMany(It.IsAny<Expression<Func<DomainNotification, bool>>>(), It.IsAny<UpdateDefinition<DomainNotification>>()))
            .Callback<Expression<Func<DomainNotification, bool>>, UpdateDefinition<DomainNotification>>((filter, update) =>
                {
                    capturedFilter = filter;
                    capturedUpdate = update;
                }
            )
            .Returns(Task.CompletedTask);

        await _subject.MarkNotificationsAsRead(ids);

        var predicate = capturedFilter.Compile();
        predicate(new DomainNotification { Id = "n1", Owner = "user1" }).Should().BeTrue();
        predicate(new DomainNotification { Id = "n1", Owner = "user2" }).Should().BeFalse();
        predicate(new DomainNotification { Id = "n3", Owner = "user1" }).Should().BeFalse();
        capturedUpdate.RenderUpdate().Should().BeEquivalentTo(Builders<DomainNotification>.Update.Set(x => x.Read, true).RenderUpdate());
        _mockClient.Verify(x => x.ReceiveRead(ids), Times.Once);
    }

    [Fact]
    public async Task Delete_ShouldDeleteAndNotifyViaSignalR()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("user1");
        var ids = new List<string> { "n1", "n2" };
        Expression<Func<DomainNotification, bool>> capturedFilter = null;
        _mockNotificationsContext.Setup(x => x.DeleteMany(It.IsAny<Expression<Func<DomainNotification, bool>>>()))
                                 .Callback<Expression<Func<DomainNotification, bool>>>(filter => capturedFilter = filter)
                                 .Returns(Task.CompletedTask);

        await _subject.Delete(ids);

        var predicate = capturedFilter.Compile();
        predicate(new DomainNotification { Id = "n1", Owner = "user1" }).Should().BeTrue();
        predicate(new DomainNotification { Id = "n1", Owner = "user2" }).Should().BeFalse();
        predicate(new DomainNotification { Id = "n3", Owner = "user1" }).Should().BeFalse();
        _mockClient.Verify(x => x.ReceiveClear(ids), Times.Once);
    }

    [Fact]
    public async Task Add_ShouldLogError_WhenExceptionOccurs()
    {
        var logged = new TaskCompletionSource<Exception>();
        _mockObjectIdConversionService.Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Throws(new InvalidOperationException("test error"));
        _mockLogger.Setup(x => x.LogError(It.IsAny<Exception>())).Callback<Exception>(ex => logged.TrySetResult(ex));

        var notification = new DomainNotification { Owner = "user1", Message = "Test" };

        _subject.Add(notification);

        var error = await logged.Task.WaitAsync(TimeSpan.FromSeconds(5));
        error.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("test error");
    }

    [Fact]
    public void SendTeamspeakNotification_ShouldDoNothing_WhenNotificationsDisabled()
    {
        _mockVariablesService.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(false);

        _subject.SendTeamspeakNotification(new List<int> { 1, 2 }, "test message");

        _mockEventBus.Verify(x => x.Send(It.IsAny<TeamspeakMessageEventData>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void SendTeamspeakNotification_ShouldSendEvent_WhenNotificationsEnabled()
    {
        _subject.SendTeamspeakNotification(new List<int> { 1, 2 }, "test message");

        _mockEventBus.Verify(x => x.Send(It.Is<TeamspeakMessageEventData>(d => d.Message == "test message"), It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public void SendTeamspeakNotification_ShouldReplaceHtmlLinksWithTeamspeakFormat()
    {
        _subject.SendTeamspeakNotification(new List<int> { 1 }, "<a href='http://example.com'>click</a>");

        _mockEventBus.Verify(
            x => x.Send(It.Is<TeamspeakMessageEventData>(d => d.Message == "[url]http://example.com[/url]click"), It.IsAny<string>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Add_ShouldStillSendTeamspeak_WhenTheEmailFails()
    {
        var failure = new TimeoutException("smtp is away");
        var account = new DomainAccount
        {
            Id = "user1",
            Email = "user@example.com",
            MembershipState = MembershipState.Member,
            TeamspeakIdentities = [7],
            Settings = new AccountSettings { NotificationsEmail = true, NotificationsTeamspeak = true }
        };
        _mockAccountContext.Setup(x => x.GetSingle("user1")).Returns(account);
        _mockSendEmailCommand.Setup(x => x.ExecuteAsync(It.IsAny<SendTemplatedEmailCommandArgs>())).ThrowsAsync(failure);
        var teamspeakSent = new TaskCompletionSource<string>();
        _mockEventBus.Setup(x => x.Send(It.IsAny<TeamspeakMessageEventData>(), It.IsAny<string>()))
                     .Callback<EventData, string>((data, _) => teamspeakSent.TrySetResult(((TeamspeakMessageEventData)data).Message));

        _subject.Add(new DomainNotification { Owner = "user1", Message = "Hi" });

        (await teamspeakSent.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be("Hi");
        _mockLogger.Verify(x => x.LogError(failure), Times.Once);
    }
}
