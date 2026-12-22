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
    private const string RecruiterUnitId = "recruiter-unit-id";

    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<IDisplayNameService> _mockDisplayNameService = new();
    private readonly Mock<IRanksService> _mockRanksService = new();
    private readonly Mock<IVariablesService> _mockVariablesService = new();
    private readonly Mock<IAccountMapper> _mockAccountMapper = new();
    private readonly RecruitmentService _subject;

    public RecruitmentServiceTests()
    {
        _mockVariablesService.Setup(x => x.GetVariable("UNIT_ID_RECRUITMENT"))
                             .Returns(new DomainVariableItem { Key = "UNIT_ID_RECRUITMENT", Item = RecruiterUnitId });

        _subject = new RecruitmentService(
            _mockAccountContext.Object,
            _mockUnitsContext.Object,
            _mockHttpContextService.Object,
            _mockDisplayNameService.Object,
            _mockRanksService.Object,
            _mockVariablesService.Object,
            _mockAccountMapper.Object
        );
    }

    private static DomainAccount CreateAccount(string id, string firstname = "John", string lastname = "Doe", string rank = "Private", bool sr1Enabled = true)
    {
        return new DomainAccount
        {
            Id = id,
            Firstname = firstname,
            Lastname = lastname,
            Rank = rank,
            Settings = new AccountSettings { Sr1Enabled = sr1Enabled }
        };
    }

    private void SetupRecruiterUnit(List<string> members, ChainOfCommand chainOfCommand = null)
    {
        _mockUnitsContext.Setup(x => x.GetSingle(RecruiterUnitId))
        .Returns(
            new DomainUnit
            {
                Id = RecruiterUnitId,
                Members = members,
                ChainOfCommand = chainOfCommand ?? new ChainOfCommand()
            }
        );
    }

    private void SetupAccountLookup(params DomainAccount[] accounts)
    {
        foreach (var account in accounts)
        {
            _mockAccountContext.Setup(x => x.GetSingle(account.Id)).Returns(account);
        }
    }

    [Fact]
    public void GetRecruiterAccounts_ReturnsMemberAccounts()
    {
        var account1 = CreateAccount("id1", "Alice", "Smith", "Private");
        var account2 = CreateAccount("id2", "Bob", "Jones", "Corporal");
        SetupRecruiterUnit(["id1", "id2"]);
        SetupAccountLookup(account1, account2);

        var result = _subject.GetRecruiterAccounts().ToList();

        result.Should().HaveCount(2);
        result.Select(x => x.Id).Should().Contain("id1").And.Contain("id2");
    }

    [Fact]
    public void GetRecruiterAccounts_SortedByRankThenLastnameThenFirstname()
    {
        var account1 = CreateAccount("id1", "Charlie", "Beta", "Private");
        var account2 = CreateAccount("id2", "Alice", "Beta", "Private");
        var account3 = CreateAccount("id3", "Bob", "Alpha", "Private");
        SetupRecruiterUnit(["id1", "id2", "id3"]);
        SetupAccountLookup(account1, account2, account3);

        _mockRanksService.Setup(x => x.IsSuperior(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        var result = _subject.GetRecruiterAccounts(skipSortByRank: false).ToList();

        result[0].Lastname.Should().Be("Alpha");
        result[1].Firstname.Should().Be("Alice");
        result[2].Firstname.Should().Be("Charlie");
    }

    [Fact]
    public void GetRecruiterAccounts_SkipSortByRank_ReturnsUnsorted()
    {
        var account1 = CreateAccount("id1", "Charlie", "Zulu", "Private");
        var account2 = CreateAccount("id2", "Alice", "Alpha", "Corporal");
        SetupRecruiterUnit(["id1", "id2"]);
        SetupAccountLookup(account1, account2);

        var result = _subject.GetRecruiterAccounts(skipSortByRank: true).ToList();

        result[0].Id.Should().Be("id1");
        result[1].Id.Should().Be("id2");
    }

    [Fact]
    public void GetRecruiterLeadAccountIds_AllPositionsFilled_ReturnsFourIds()
    {
        var chainOfCommand = new ChainOfCommand
        {
            First = "lead1",
            Second = "lead2",
            Third = "lead3",
            Nco = "lead4"
        };
        SetupRecruiterUnit([], chainOfCommand);

        var result = _subject.GetRecruiterLeadAccountIds();

        result.Should().BeEquivalentTo(["lead1", "lead2", "lead3", "lead4"]);
    }

    [Fact]
    public void GetRecruiterLeadAccountIds_SomePositionsEmpty_ReturnsOnlyFilledPositions()
    {
        var chainOfCommand = new ChainOfCommand
        {
            First = "lead1",
            Second = "",
            Third = null,
            Nco = "lead4"
        };
        SetupRecruiterUnit([], chainOfCommand);

        var result = _subject.GetRecruiterLeadAccountIds();

        result.Should().BeEquivalentTo(["lead1", "lead4"]);
    }

    [Fact]
    public void GetRecruiterLeadAccountIds_NoChainOfCommand_ReturnsEmptyList()
    {
        SetupRecruiterUnit([]);

        var result = _subject.GetRecruiterLeadAccountIds();

        result.Should().BeEmpty();
    }

    [Fact]
    public void IsRecruiter_AccountIsInRecruiterUnit_ReturnsTrue()
    {
        var account = CreateAccount("id1");
        SetupRecruiterUnit(["id1"]);
        SetupAccountLookup(account);

        var result = _subject.IsRecruiter(account);

        result.Should().BeTrue();
    }

    [Fact]
    public void IsRecruiter_AccountIsNotInRecruiterUnit_ReturnsFalse()
    {
        var account = CreateAccount("id1");
        var otherAccount = CreateAccount("id2");
        SetupRecruiterUnit(["id2"]);
        SetupAccountLookup(otherAccount);

        var result = _subject.IsRecruiter(account);

        result.Should().BeFalse();
    }

    [Fact]
    public void IsRecruiterLead_AccountProvidedAndIsLead_ReturnsTrue()
    {
        var account = CreateAccount("lead1");
        var chainOfCommand = new ChainOfCommand { First = "lead1" };
        SetupRecruiterUnit([], chainOfCommand);

        var result = _subject.IsRecruiterLead(account);

        result.Should().BeTrue();
    }

    [Fact]
    public void IsRecruiterLead_AccountProvidedAndIsNotLead_ReturnsFalse()
    {
        var account = CreateAccount("not-a-lead");
        var chainOfCommand = new ChainOfCommand { First = "lead1" };
        SetupRecruiterUnit([], chainOfCommand);

        var result = _subject.IsRecruiterLead(account);

        result.Should().BeFalse();
    }

    [Fact]
    public void IsRecruiterLead_AccountNull_UsesHttpContextUserId()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("lead1");
        var chainOfCommand = new ChainOfCommand { First = "lead1" };
        SetupRecruiterUnit([], chainOfCommand);

        var result = _subject.IsRecruiterLead();

        result.Should().BeTrue();
        _mockHttpContextService.Verify(x => x.GetUserId(), Times.Once);
    }

    [Fact]
    public void IsRecruiterLead_AccountNull_UserIdNotInLeads_ReturnsFalse()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("not-a-lead");
        var chainOfCommand = new ChainOfCommand { First = "lead1" };
        SetupRecruiterUnit([], chainOfCommand);

        var result = _subject.IsRecruiterLead();

        result.Should().BeFalse();
    }
}
