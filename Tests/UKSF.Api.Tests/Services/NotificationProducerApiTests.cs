using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class NotificationProducerApiTests
{
    [Fact]
    public async Task Review_request_sets_kind_names_and_keeps_the_message()
    {
        var requester = new DomainAccount
        {
            Id = "req",
            Firstname = "Sam",
            Lastname = "Whitlock",
            Rank = "Corporal"
        };
        var reviewer = new DomainAccount
        {
            Id = "rev",
            Firstname = "Alex",
            Lastname = "Jones",
            Rank = "Sergeant"
        };
        var recipient = new DomainAccount
        {
            Id = "recip",
            Firstname = "Tom",
            Lastname = "Mercer",
            Rank = "Private",
            UnitAssignment = "Air Troop"
        };
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("recip")).Returns(recipient);
        accounts.Setup(x => x.GetSingle("rev")).Returns(reviewer);
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName(requester)).Returns("Cpl.Whitlock.S");
        names.Setup(x => x.GetDisplayName(recipient)).Returns("Pte.Mercer.T");
        var accountService = new Mock<IAccountService>();
        accountService.Setup(x => x.GetUserAccount()).Returns(requester);
        var chain = new Mock<IChainOfCommandService>();
        chain.Setup(x => x.ResolveChain(It.IsAny<ChainOfCommandMode>(), It.IsAny<string>(), It.IsAny<DomainUnit>(), It.IsAny<DomainUnit>()))
             .Returns(new HashSet<string> { "rev" });
        DomainNotification sent = null;
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(n => sent = n);
        var subject = new CommandRequestService(
            accounts.Object,
            new Mock<IUnitsContext>().Object,
            new Mock<ICommandRequestContext>().Object,
            new Mock<ICommandRequestArchiveContext>().Object,
            notifications.Object,
            names.Object,
            accountService.Object,
            chain.Object,
            new Mock<IRanksService>().Object,
            new Mock<IUksfLogger>().Object
        );

        await subject.Add(
            new DomainCommandRequest
            {
                Recipient = "recip",
                Type = CommandRequestType.Promotion,
                Value = "Corporal"
            }
        );

        sent.Kind.Should().Be(NotificationKind.ReviewNeeded);
        sent.Actor.Should().Be("Cpl.Whitlock.S");
        sent.Subject.Should().Be("Pte.Mercer.T");
        sent.Detail.Should().Be("a promotion request");
        sent.Message.Should().Be("Cpl.Whitlock.S requires your review on a promotion request for Pte.Mercer.T");
    }

    [Fact]
    public async Task Recruitment_entry_sets_recruitment_kind_and_application_names()
    {
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("id"))
        .Returns(
            new DomainAccount
            {
                Id = "id",
                Firstname = "Tom",
                Lastname = "Mercer",
                Application = new DomainApplication { Recruiter = "rec1" }
            }
        );
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.GetNextRecruiterForApplication()).Returns("rec1");
        recruitment.Setup(x => x.GetRecruiterLeadAccountIds()).Returns(new List<string> { "lead1" });
        var assignment = new Mock<IAssignmentService>();
        var memberNotice = new DomainNotification { Message = "You have been assigned as an Applicant and promoted to Candidate" };
        assignment.Setup(x => x.UpdateUnitRankAndRole("id", "", "Applicant", "Candidate", "", "", "you were entered into the recruitment process"))
                  .ReturnsAsync(memberNotice);
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName("rec1")).Returns("Sgt.Recruiter");
        names.Setup(x => x.GetDisplayName(It.IsAny<DomainAccount>())).Returns("Sgt.Recruiter");
        var threads = new Mock<ICreateCommentThreadCommand>();
        threads.Setup(x => x.ExecuteAsync(It.IsAny<string[]>(), It.IsAny<ThreadMode>())).ReturnsAsync(new DomainCommentThread { Id = "thread" });
        var sent = new List<DomainNotification>();
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(n => sent.Add(n));
        var subject = new CreateApplicationCommand(
            accounts.Object,
            recruitment.Object,
            assignment.Object,
            notifications.Object,
            names.Object,
            new Mock<ICommentThreadService>().Object,
            threads.Object,
            new Mock<IUksfLogger>().Object
        );

        await subject.ExecuteAsync("id", new Account { Firstname = "Tom", Lastname = "Mercer" });

        memberNotice.Kind.Should().Be(NotificationKind.Recruitment);
        sent.Should()
            .Contain(n => n.Kind == NotificationKind.Application &&
                          n.Subject == "Tom Mercer" &&
                          n.Detail == "assigned" &&
                          n.Message == "You have been assigned Tom Mercer's application"
            );
        sent.Should()
            .Contain(n => n.Actor == "Sgt.Recruiter" &&
                          n.Subject == "Tom Mercer" &&
                          n.Detail == "assignedOther" &&
                          n.Message == "Sgt.Recruiter has been assigned Tom Mercer's application"
            );
    }

    [Fact]
    public async Task Comment_reply_sets_actor_quote_and_keeps_the_message()
    {
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("thread")).Returns(new DomainCommentThread { Id = "thread" });
        var threadService = new Mock<ICommentThreadService>();
        threadService.Setup(x => x.GetCommentThreadParticipants("thread"))
        .Returns(
            new List<string>
            {
                "author",
                "other",
                "hidden"
            }
        );
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainAccount, bool>>())).Returns(new DomainAccount { Id = "applicant" });
        var names = new Mock<IDisplayNameService>();
        names.Setup(x => x.GetDisplayName("author")).Returns("Sgt.Holloway.P");
        var http = new Mock<IHttpContextService>();
        http.Setup(x => x.GetUserId()).Returns("author");
        var all = new List<DomainNotification>();
        var notifications = new Mock<INotificationsService>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(all.Add);
        var access = new Mock<ICommentThreadAccess>();
        access.Setup(x => x.ReadersFor("thread")).Returns((string userId) => userId == "other");
        var subject = new CommentThreadController(
            accounts.Object,
            threads.Object,
            threadService.Object,
            names.Object,
            notifications.Object,
            http.Object,
            access.Object
        );

        await subject.AddComment("thread", new DomainComment { Content = "Welcome aboard" });

        all.Select(x => x.Owner).Should().Equal("other");
        var sent = all[0];
        sent.Kind.Should().Be(NotificationKind.NewReply);
        sent.Actor.Should().Be("Sgt.Holloway.P");
        sent.Quote.Should().Be("Welcome aboard");
        sent.Message.Should().Be("Sgt.Holloway.P replied to a comment:\n\"Welcome aboard\"");
    }

    [Fact]
    public async Task Application_update_and_transfer_and_test_keep_their_messages()
    {
        var notifications = new Mock<INotificationsService>();
        var sent = new List<DomainNotification>();
        notifications.Setup(x => x.Add(It.IsAny<DomainNotification>())).Callback<DomainNotification>(sent.Add);
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("app"))
        .Returns(
            new DomainAccount
            {
                Id = "app",
                Firstname = "Tom",
                Lastname = "Mercer",
                Application = new DomainApplication { Recruiter = "rec", State = ApplicationState.Waiting }
            }
        );
        var httpContext = new Mock<IHttpContextService>();
        httpContext.Setup(x => x.GetUserId()).Returns("app");
        var applications = new ApplicationsController(accounts.Object, notifications.Object, new Mock<IUksfLogger>().Object, httpContext.Object);
        await applications.Update("app", new Account());
        var http = new Mock<IHttpContextService>();
        http.Setup(x => x.UserHasPermission(Permissions.Admin)).Returns(true);
        http.Setup(x => x.GetUserId()).Returns("admin");
        var recruitment = new RecruitmentController(
            accounts.Object,
            new Mock<IRecruitmentService>().Object,
            new Mock<IDisplayNameService>().Object,
            notifications.Object,
            http.Object,
            new Mock<IVariablesService>().Object,
            new Mock<UKSF.Api.Queries.IGetCompletedApplicationsPagedQueryHandler>().Object,
            new Mock<UKSF.Api.Mappers.ICompletedApplicationMapper>().Object,
            new Mock<IUksfLogger>().Object
        );
        await recruitment.PostReassignment("app", new AssignRecruiterRequest { NewRecruiter = "next" });
        new NotificationsController(notifications.Object, http.Object).TestNotification();

        sent[0].Kind.Should().Be(NotificationKind.Application);
        sent[0].Actor.Should().Be("Tom Mercer");
        sent[0].Message.Should().Be("Tom Mercer updated their application");
        sent[1].Kind.Should().Be(NotificationKind.Application);
        sent[1].Subject.Should().Be("Tom Mercer");
        sent[1].Message.Should().Be("Tom Mercer's application has been transferred to you");
        sent[2].Kind.Should().Be(NotificationKind.Test);
        sent[2].Quote.Should().Be("Many things were said that day but none greater than the declaration of autodefenstration");
        sent[2].Message.Should().Be("This comment is a test:\n\"Many things were said that day but none greater than the declaration of autodefenstration\"");
    }
}
