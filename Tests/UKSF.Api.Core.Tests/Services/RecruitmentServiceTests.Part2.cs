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
    public void GetNextRecruiterForApplication_SelectsRecruiterWithFewestWaiting()
    {
        var recruiter1 = CreateAccount("r1", sr1Enabled: true);
        var recruiter2 = CreateAccount("r2", sr1Enabled: true);
        SetupRecruiterUnit(["r1", "r2"]);
        SetupAccountLookup(recruiter1, recruiter2);

        var waitingApps = new List<DomainAccount>
        {
            new() { Id = "app1", Application = new DomainApplication { State = ApplicationState.Waiting, Recruiter = "r1" } },
            new() { Id = "app2", Application = new DomainApplication { State = ApplicationState.Waiting, Recruiter = "r1" } }
        };
        var completeApps = new List<DomainAccount>();

        _mockAccountContext.Setup(x => x.Get(It.Is<Func<DomainAccount, bool>>(f => f(waitingApps[0])))).Returns(waitingApps);
        _mockAccountContext.Setup(x => x.Get(
                                      It.Is<Func<DomainAccount, bool>>(f => !f(waitingApps[0]) &&
                                                                            f(
                                                                                new DomainAccount
                                                                                {
                                                                                    Application = new DomainApplication
                                                                                    {
                                                                                        State = ApplicationState.Accepted
                                                                                    }
                                                                                }
                                                                            )
                                      )
                                  )
                           )
                           .Returns(completeApps);

        var result = _subject.GetNextRecruiterForApplication();

        result.Should().Be("r2");
    }

    [Fact]
    public void GetNextRecruiterForApplication_TieInWaiting_BreaksByFewestComplete()
    {
        var recruiter1 = CreateAccount("r1", sr1Enabled: true);
        var recruiter2 = CreateAccount("r2", sr1Enabled: true);
        SetupRecruiterUnit(["r1", "r2"]);
        SetupAccountLookup(recruiter1, recruiter2);

        var waitingApps = new List<DomainAccount>();
        var completeApps = new List<DomainAccount>
        {
            new() { Id = "c1", Application = new DomainApplication { State = ApplicationState.Accepted, Recruiter = "r1" } },
            new() { Id = "c2", Application = new DomainApplication { State = ApplicationState.Accepted, Recruiter = "r1" } },
            new() { Id = "c3", Application = new DomainApplication { State = ApplicationState.Accepted, Recruiter = "r2" } }
        };

        _mockAccountContext.Setup(x => x.Get(
                                      It.Is<Func<DomainAccount, bool>>(f => f(
                                                                           new DomainAccount
                                                                           {
                                                                               Application = new DomainApplication { State = ApplicationState.Waiting }
                                                                           }
                                                                       )
                                      )
                                  )
                           )
                           .Returns(waitingApps);
        _mockAccountContext.Setup(x => x.Get(
                                      It.Is<Func<DomainAccount, bool>>(f => f(
                                                                           new DomainAccount
                                                                           {
                                                                               Application = new DomainApplication { State = ApplicationState.Accepted }
                                                                           }
                                                                       )
                                      )
                                  )
                           )
                           .Returns(completeApps);

        var result = _subject.GetNextRecruiterForApplication();

        result.Should().Be("r2");
    }

    [Fact]
    public void GetNextRecruiterForApplication_NoSr1EnabledRecruiters_ReturnsEmptyString()
    {
        var recruiter1 = CreateAccount("r1", sr1Enabled: false);
        var recruiter2 = CreateAccount("r2", sr1Enabled: false);
        SetupRecruiterUnit(["r1", "r2"]);
        SetupAccountLookup(recruiter1, recruiter2);

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());

        var result = _subject.GetNextRecruiterForApplication();

        result.Should().BeEmpty();
    }

    [Fact]
    public void GetNextRecruiterForApplication_NoRecruiters_ReturnsEmptyString()
    {
        SetupRecruiterUnit([]);

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns(new List<DomainAccount>());

        var result = _subject.GetNextRecruiterForApplication();

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task SetApplicationRecruiter_UpdatesAccountApplicationRecruiter()
    {
        var accountId = "account-id";
        var newRecruiter = "new-recruiter-id";

        await _subject.SetApplicationRecruiter(accountId, newRecruiter);

        _mockAccountContext.Verify(x => x.Update(accountId, It.IsAny<MongoDB.Driver.UpdateDefinition<DomainAccount>>()), Times.Once);
    }

    [Fact]
    public void GetStats_AllAccounts_ReturnsCorrectStatistics()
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
                    DateAccepted = now.AddDays(-5)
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
                    DateAccepted = now.AddDays(-12)
                }
            },
            new()
            {
                Id = "a3",
                Application = new DomainApplication
                {
                    State = ApplicationState.Waiting,
                    Recruiter = "r1",
                    DateCreated = now.AddDays(-3)
                }
            }
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) => accounts.Where(predicate));

        var result = _subject.GetStats(string.Empty, false).ToList();

        result.Should().HaveCount(5);
        result.First(x => x.FieldName == "Accepted applications").FieldValue.Should().Be("1");
        result.First(x => x.FieldName == "Rejected applications").FieldValue.Should().Be("1");
        result.First(x => x.FieldName == "Waiting applications").FieldValue.Should().Be("1");
        result.First(x => x.FieldName == "Enlistment Rate").FieldValue.Should().Be("50%");
    }

    [Fact]
    public void GetStats_FilteredByAccount_ReturnsOnlyThatRecruitersStats()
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
                    DateAccepted = now.AddDays(-5)
                }
            },
            new()
            {
                Id = "a2",
                Application = new DomainApplication
                {
                    State = ApplicationState.Accepted,
                    Recruiter = "r2",
                    DateCreated = now.AddDays(-8),
                    DateAccepted = now.AddDays(-3)
                }
            }
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) => accounts.Where(predicate));

        var result = _subject.GetStats("r1", false).ToList();

        result.First(x => x.FieldName == "Accepted applications").FieldValue.Should().Be("1");
    }

    [Fact]
    public void GetStats_MonthlyFilter_OnlyIncludesRecentApplications()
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
                    DateAccepted = now.AddDays(-5)
                }
            },
            new()
            {
                Id = "a2",
                Application = new DomainApplication
                {
                    State = ApplicationState.Accepted,
                    Recruiter = "r1",
                    DateCreated = now.AddDays(-90),
                    DateAccepted = now.AddDays(-60)
                }
            }
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()))
                           .Returns((Func<DomainAccount, bool> predicate) => accounts.Where(predicate));

        var result = _subject.GetStats(string.Empty, true).ToList();

        result.First(x => x.FieldName == "Accepted applications").FieldValue.Should().Be("1");
    }
}
