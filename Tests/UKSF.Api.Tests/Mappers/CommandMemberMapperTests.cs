using System.Collections.Generic;
using FluentAssertions;
using MongoDB.Bson;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Mappers;
using Xunit;

namespace UKSF.Api.Tests.Mappers;

public class CommandMemberMapperTests
{
    private readonly CommandMemberMapper _subject = new();

    [Fact]
    public void ShouldMapNationAndAttachedTroop()
    {
        var troopId = ObjectId.GenerateNewId().ToString();
        var unit = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "SFM",
            Parent = ObjectId.Empty.ToString()
        };
        CommandMemberAccount member = new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Firstname = "Peter",
            Lastname = "Holloway",
            Nation = "NL",
            AttachedTroop = troopId,
            Qualifications = new Qualifications { Medic = true },
            Trainings = [],
            Rank = new DomainRank { Name = "Sergeant", Abbreviation = "Sgt" },
            Role = new DomainRole { Name = "NCOiC SFM" },
            Unit = unit,
            ParentUnits = [],
            Units = new List<DomainUnit> { unit }
        };

        var subject = _subject.MapCommandMemberToAccount(member);

        subject.Nation.Should().Be("NL");
        subject.AttachedTroop.Should().Be(troopId);
        subject.Lastname.Should().Be("Holloway");
    }

    [Fact]
    public void ShouldLeaveAttachedTroopEmptyWhenNotAttached()
    {
        var unit = new DomainUnit
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Air Troop",
            Parent = ObjectId.Empty.ToString()
        };
        CommandMemberAccount member = new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Firstname = "Jan",
            Lastname = "Kowalski",
            Nation = "DE",
            Qualifications = new Qualifications(),
            Trainings = [],
            Rank = new DomainRank { Name = "Private", Abbreviation = "Pte" },
            Role = new DomainRole { Name = "Rifleman" },
            Unit = unit,
            ParentUnits = [],
            Units = new List<DomainUnit> { unit }
        };

        var subject = _subject.MapCommandMemberToAccount(member);

        subject.Nation.Should().Be("DE");
        subject.AttachedTroop.Should().BeNull();
    }
}
