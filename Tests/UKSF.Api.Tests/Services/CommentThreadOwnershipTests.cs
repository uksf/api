using System;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class CommentThreadOwnershipTests
{
    [Fact]
    public void Former_recruiter_in_stored_authors_cannot_read_internal_thread()
    {
        var thread = new DomainCommentThread
        {
            Id = "internal",
            Mode = ThreadMode.Recruiter,
            Authors = ["former"]
        };
        var applicant = new DomainAccount { Id = "applicant", Application = new DomainApplication { RecruiterCommentThread = "internal" } };
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("former")).Returns(new DomainAccount { Id = "former" });
        accounts.Setup(x => x.GetSingle(It.IsAny<Func<DomainAccount, bool>>())).Returns(applicant);
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("internal")).Returns(thread);
        var access = CreateAccess(threads, accounts);

        access.CanReadFor("internal", "former").Should().BeFalse();
    }

    [Fact]
    public void Unowned_all_thread_is_not_public()
    {
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("orphan")).Returns(new DomainCommentThread { Id = "orphan", Mode = ThreadMode.All });
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("member")).Returns(new DomainAccount { Id = "member" });
        var access = CreateAccess(threads, accounts);

        access.CanReadFor("orphan", "member").Should().BeFalse();
    }

    private static CommentThreadAccess CreateAccess(Mock<ICommentThreadContext> threads, Mock<IAccountContext> accounts)
    {
        return new CommentThreadAccess(
            threads.Object,
            Mock.Of<IBoardContext>(),
            Mock.Of<IBoardService>(),
            new BoardAccess(accounts.Object, Mock.Of<IUnitsService>()),
            accounts.Object,
            Mock.Of<IAccountService>(),
            Mock.Of<IRanksService>(),
            Mock.Of<IRecruitmentService>(),
            Mock.Of<IHttpContextService>()
        );
    }
}
