using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationProducerCoreTests
{
    [Fact]
    public async Task Assignment_sets_kind_quote_and_keeps_the_message()
    {
        var accounts = new Mock<IAccountContext>();
        var account = new DomainAccount
        {
            Id = "member1",
            Rank = "Private",
            Firstname = "John",
            Lastname = "Doe"
        };
        accounts.Setup(x => x.GetSingle("member1")).Returns(account);
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName("member1")).Returns("Cpl.J.Doe");
        var ranks = new Mock<IRanksService>();
        ranks.Setup(x => x.IsSuperior("Corporal", "Private")).Returns(true);
        var subject = new AssignmentService(
            accounts.Object,
            new Mock<IUnitsContext>().Object,
            new Mock<IServiceRecordService>().Object,
            ranks.Object,
            new Mock<IUnitsService>().Object,
            new Mock<IChainOfCommandService>().Object,
            names.Object,
            new Mock<IEventBus>().Object
        );

        var result = await subject.UpdateUnitRankAndRole("member1", rankString: "Corporal");

        result.Kind.Should().Be(NotificationKind.AssignmentChanged);
        result.Detail.Should().Be("You have been promoted to Corporal");
        result.Quote.Should().Be("Change your TeamSpeak and Arma name to Cpl.J.Doe");
        result.Message.Should().Be("You have been promoted to Corporal. Please change your TeamSpeak and Arma name to Cpl.J.Doe");
    }

    [Fact]
    public async Task Medic_sever_sets_kind_and_keeps_both_messages()
    {
        var accounts = new Mock<IAccountContext>();
        var account = new DomainAccount
        {
            Id = "rec",
            UnitAssignment = "SFM",
            AttachedTroop = "troop"
        };
        accounts.Setup(x => x.GetSingle("rec")).Returns(account);
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.GetSingle("troop"))
        .Returns(
            new DomainUnit
            {
                Id = "troop",
                Name = "Air Troop",
                ChainOfCommand = new ChainOfCommand { First = "cmd" }
            }
        );
        units.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainUnit, bool>>()))
             .Returns(new DomainUnit { Name = "SFM", ChainOfCommand = new ChainOfCommand { First = "sfm" } });
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName(account)).Returns("Cpl.Mercer.T");
        DomainNotification self = null;
        DomainNotification commander = null;
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>()))
                     .Callback<DomainNotification>(n =>
                         {
                             if (n.Owner == "rec")
                             {
                                 self = n;
                             }
                             else
                             {
                                 commander = n;
                             }
                         }
                     );
        var subject = new MedicAttachmentService(
            accounts.Object,
            units.Object,
            new Mock<IChainOfCommandService>().Object,
            names.Object,
            notifications.Object,
            new Mock<IUksfLogger>().Object
        );

        await subject.SeverAttachment("rec", "left the unit");

        self.Kind.Should().Be(NotificationKind.MedicAttachment);
        self.Actor.Should().BeNull();
        self.Detail.Should().Be("Your medic attachment to Air Troop was removed (left the unit)");
        self.Message.Should().Be("Your medic attachment to Air Troop was removed (left the unit)");
        commander.Kind.Should().Be(NotificationKind.MedicAttachment);
        commander.Actor.Should().Be("Cpl.Mercer.T");
        commander.Detail.Should().Be("Cpl.Mercer.T's medic attachment to Air Troop was removed (left the unit)");
        commander.Message.Should().Be("Cpl.Mercer.T's medic attachment to Air Troop was removed (left the unit)");
    }

    [Fact]
    public async Task Application_state_change_sets_actor_subject_and_keeps_the_message()
    {
        var accounts = new Mock<IAccountContext>();
        var account = new DomainAccount
        {
            Id = "applicant",
            Firstname = "Tom",
            Lastname = "Mercer",
            Application = new DomainApplication { Recruiter = "recruiter", State = ApplicationState.Waiting }
        };
        accounts.Setup(x => x.GetSingle("applicant")).Returns(account);
        var notifications = new Mock<INotificationsService>();
        DomainNotification sent = null;
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(n => sent = n);
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.GetRecruiterLeadAccountIds()).Returns(new List<string>());
        var http = new Mock<IHttpContextService>();
        http.Setup(x => x.GetUserId()).Returns("session");
        http.Setup(x => x.GetUserDisplayName(false)).Returns("Maj.Ashworth.R");
        var subject = new UpdateApplicationCommand(
            accounts.Object,
            new Mock<IAssignmentService>().Object,
            notifications.Object,
            recruitment.Object,
            http.Object,
            new Mock<IUksfLogger>().Object
        );

        await subject.ExecuteAsync("applicant", ApplicationState.Accepted);

        sent.Kind.Should().Be(NotificationKind.Application);
        sent.Actor.Should().Be("Maj.Ashworth.R");
        sent.Subject.Should().Be("Tom Mercer");
        sent.Detail.Should().Be("accepted");
        sent.Message.Should().Be("Tom Mercer's application was Accepted by Maj.Ashworth.R");
    }
}
