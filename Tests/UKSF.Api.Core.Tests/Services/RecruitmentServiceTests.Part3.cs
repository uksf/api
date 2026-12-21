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
    public void GetStats_NoProcessedApplications_ReturnsZeroAverageAndZeroEnlistmentRate()
    {
        var now = DateTime.UtcNow;
        var accounts = new List<DomainAccount>
        {
            new()
            {
                Id = "a1",
                Application = new DomainApplication
                {
                    State = ApplicationState.Waiting,
                    Recruiter = "r1",
                    DateCreated = now.AddDays(-5)
                }
            }
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) => accounts.Where(predicate));

        var result = _subject.GetStats(string.Empty, false).ToList();

        result.First(x => x.FieldName == "Average processing time").FieldValue.Should().Be("0 Days");
        result.First(x => x.FieldName == "Enlistment Rate").FieldValue.Should().Be("0%");
        result.First(x => x.FieldName == "Waiting applications").FieldValue.Should().Be("1");
    }

    [Fact]
    public void GetStats_AverageProcessingTime_CalculatedCorrectly()
    {
        var now = DateTime.UtcNow;
        var accounts = new List<DomainAccount>
        {
            new()
            {
                Id = "a1",
                Application = new DomainApplication
                {
                    State = ApplicationState.Accepted,
                    Recruiter = "r1",
                    DateCreated = now.AddDays(-10),
                    DateAccepted = now
                }
            },
            new()
            {
                Id = "a2",
                Application = new DomainApplication
                {
                    State = ApplicationState.Rejected,
                    Recruiter = "r1",
                    DateCreated = now.AddDays(-20),
                    DateAccepted = now
                }
            }
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) => accounts.Where(predicate));

        var result = _subject.GetStats(string.Empty, false).ToList();

        result.First(x => x.FieldName == "Average processing time").FieldValue.Should().Be("15 Days");
    }

    [Fact]
    public void GetActiveApplications_ReturnsMappedActiveApplications()
    {
        var now = DateTime.UtcNow;
        var waitingAccount = new DomainAccount
        {
            Id = "a1",
            Steamname = "steam123",
            Application = new DomainApplication
            {
                State = ApplicationState.Waiting,
                Recruiter = "r1",
                DateCreated = now.AddDays(-5)
            }
        };
        var mappedAccount = new Account { Id = "a1" };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) =>
                               {
                                   var allAccounts = new List<DomainAccount> { waitingAccount };
                                   return allAccounts.Where(predicate);
                               }
                           );

        _mockAccountMapper.Setup(x => x.MapToAccount(waitingAccount)).Returns(mappedAccount);
        _mockDisplayNameService.Setup(x => x.GetDisplayName("r1")).Returns("Recruiter One");

        var result = _subject.GetActiveApplications();

        result.Should().HaveCount(1);
        result[0].Account.Should().Be(mappedAccount);
        result[0].SteamProfile.Should().Be("https://steamcommunity.com/profiles/steam123");
        result[0].DaysProcessing.Should().BeGreaterThanOrEqualTo(5);
        result[0].Recruiter.Should().Be("Recruiter One");
    }

    [Fact]
    public void GetActiveApplications_NoWaitingApplications_ReturnsEmptyList()
    {
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());

        var result = _subject.GetActiveApplications();

        result.Should().BeEmpty();
    }

    [Fact]
    public void GetActiveApplications_ProcessingDifference_IsRelativeToAverage()
    {
        var now = DateTime.UtcNow.Date;
        var waitingAccount = new DomainAccount
        {
            Id = "a1",
            Steamname = "steam1",
            Application = new DomainApplication
            {
                State = ApplicationState.Waiting,
                Recruiter = "r1",
                DateCreated = now.AddDays(-10)
            }
        };
        var completedAccount = new DomainAccount
        {
            Id = "a2",
            Application = new DomainApplication
            {
                State = ApplicationState.Accepted,
                Recruiter = "r1",
                DateCreated = now.AddDays(-20),
                DateAccepted = now.AddDays(-10)
            }
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) =>
                               {
                                   var allAccounts = new List<DomainAccount> { waitingAccount, completedAccount };
                                   return allAccounts.Where(predicate);
                               }
                           );

        _mockAccountMapper.Setup(x => x.MapToAccount(waitingAccount)).Returns(new Account { Id = "a1" });
        _mockDisplayNameService.Setup(x => x.GetDisplayName("r1")).Returns("Recruiter");

        var result = _subject.GetActiveApplications();

        result.Should().HaveCount(1);
        result[0].ProcessingDifference.Should().BeGreaterThanOrEqualTo(0).And.BeLessThanOrEqualTo(1);
    }

    [Fact]
    public void GetApplication_ReturnsDetailedApplicationWithRecruiterInfo()
    {
        var now = DateTime.UtcNow;
        var recruiterAccount = CreateAccount("r1", "Jane", "Recruiter", "Sergeant");
        var account = new DomainAccount
        {
            Id = "a1",
            Dob = now.AddYears(-25),
            Steamname = "steamuser",
            Application = new DomainApplication
            {
                State = ApplicationState.Waiting,
                Recruiter = "r1",
                DateCreated = now.AddDays(-7),
                DateAccepted = DateTime.MinValue
            }
        };
        var mappedAccount = new Account { Id = "a1" };

        _mockAccountContext.Setup(x => x.GetSingle("r1")).Returns(recruiterAccount);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());
        _mockAccountMapper.Setup(x => x.MapToAccount(account)).Returns(mappedAccount);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(account)).Returns("Applicant Name");
        _mockDisplayNameService.Setup(x => x.GetDisplayName(recruiterAccount)).Returns("Jane Recruiter");
        _mockVariablesService.Setup(x => x.GetVariable("RECRUITMENT_ENTRY_AGE")).Returns(new DomainVariableItem { Key = "RECRUITMENT_ENTRY_AGE", Item = "16" });

        var result = _subject.GetApplication(account);

        result.Account.Should().Be(mappedAccount);
        result.DisplayName.Should().Be("Applicant Name");
        result.AcceptableAge.Should().Be(16);
        result.SteamProfile.Should().Be("https://steamcommunity.com/profiles/steamuser");
        result.Recruiter.Should().Be("Jane Recruiter");
        result.RecruiterId.Should().Be("r1");
        result.DaysProcessing.Should().BeGreaterThanOrEqualTo(7);
        result.Age.Should().NotBeNull();
    }

    [Fact]
    public void GetApplication_RecruiterNotFound_ReturnsEmptyRecruiterString()
    {
        var now = DateTime.UtcNow;
        var account = new DomainAccount
        {
            Id = "a1",
            Dob = now.AddYears(-20),
            Steamname = "steamuser",
            Application = new DomainApplication
            {
                State = ApplicationState.Waiting,
                Recruiter = "nonexistent",
                DateCreated = now.AddDays(-3),
                DateAccepted = DateTime.MinValue
            }
        };
        var mappedAccount = new Account { Id = "a1" };

        _mockAccountContext.Setup(x => x.GetSingle("nonexistent")).Returns((DomainAccount)null);
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());
        _mockAccountMapper.Setup(x => x.MapToAccount(account)).Returns(mappedAccount);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(account)).Returns("Display Name");
        _mockVariablesService.Setup(x => x.GetVariable("RECRUITMENT_ENTRY_AGE")).Returns(new DomainVariableItem { Key = "RECRUITMENT_ENTRY_AGE", Item = "16" });

        var result = _subject.GetApplication(account);

        result.Recruiter.Should().BeEmpty();
        result.RecruiterId.Should().BeEmpty();
    }
}
