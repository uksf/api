using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public partial class RecruitmentServiceTests
{
    [Fact]
    public void GetApplication_NextCandidateOp_IsNotEmpty()
    {
        var now = DateTime.UtcNow;
        var recruiterAccount = CreateAccount("r1");
        var account = new DomainAccount
        {
            Id = "a1",
            Dob = now.AddYears(-22),
            Steamname = "steam",
            Application = new DomainApplication
            {
                State = ApplicationState.Waiting,
                Recruiter = "r1",
                DateCreated = now.AddDays(-1),
                DateAccepted = DateTime.MinValue
            }
        };

        _mockAccountContext.Setup(x => x.GetSingle("r1")).Returns(recruiterAccount);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());
        _mockAccountMapper.Setup(x => x.MapToAccount(account)).Returns(new Account { Id = "a1" });
        _mockDisplayNameService.Setup(x => x.GetDisplayName(account)).Returns("Name");
        _mockDisplayNameService.Setup(x => x.GetDisplayName(recruiterAccount)).Returns("Recruiter");
        _mockVariablesService.Setup(x => x.GetVariable("RECRUITMENT_ENTRY_AGE")).Returns(new DomainVariableItem { Key = "RECRUITMENT_ENTRY_AGE", Item = "16" });

        var result = _subject.GetApplication(account);

        result.NextCandidateOp.Should().NotBeNullOrEmpty();
        result.NextCandidateOp.Should().BeOneOf("Today", "Tomorrow", "Tuesday", "Thursday", "Friday");
    }

    [Fact]
    public void GetApplication_AverageProcessingTime_IncludedInResult()
    {
        var now = DateTime.UtcNow;
        var recruiterAccount = CreateAccount("r1");
        var account = new DomainAccount
        {
            Id = "a1",
            Dob = now.AddYears(-22),
            Steamname = "steam",
            Application = new DomainApplication
            {
                State = ApplicationState.Waiting,
                Recruiter = "r1",
                DateCreated = now.AddDays(-5),
                DateAccepted = DateTime.MinValue
            }
        };

        var processedAccount = new DomainAccount
        {
            Id = "a2",
            Application = new DomainApplication
            {
                State = ApplicationState.Accepted,
                Recruiter = "r1",
                DateCreated = now.AddDays(-14),
                DateAccepted = now.AddDays(-7)
            }
        };

        _mockAccountContext.Setup(x => x.GetSingle("r1")).Returns(recruiterAccount);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) =>
                               {
                                   var allAccounts = new List<DomainAccount> { account, processedAccount };
                                   return allAccounts.Where(predicate);
                               }
                           );
        _mockAccountMapper.Setup(x => x.MapToAccount(account)).Returns(new Account { Id = "a1" });
        _mockDisplayNameService.Setup(x => x.GetDisplayName(account)).Returns("Name");
        _mockDisplayNameService.Setup(x => x.GetDisplayName(recruiterAccount)).Returns("Recruiter");
        _mockVariablesService.Setup(x => x.GetVariable("RECRUITMENT_ENTRY_AGE")).Returns(new DomainVariableItem { Key = "RECRUITMENT_ENTRY_AGE", Item = "16" });

        var result = _subject.GetApplication(account);

        result.AverageProcessingTime.Should().Be(7);
    }
}
