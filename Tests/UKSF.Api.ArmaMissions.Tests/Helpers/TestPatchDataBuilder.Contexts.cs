using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaMissions.Tests.Helpers;

public partial class TestPatchDataBuilder
{
    public PatchDataBuilder BuildPatchDataBuilder()
    {
        return new PatchDataBuilder(
            BuildRanksContext().Object,
            BuildAccountContext().Object,
            BuildUnitsContext().Object,
            BuildRanksService().Object,
            BuildDisplayNameService().Object
        );
    }

    private Mock<IRanksContext> BuildRanksContext()
    {
        var ranksContext = new Mock<IRanksContext>();
        ranksContext.Setup(x => x.Get()).Returns(_ranks);
        ranksContext.Setup(x => x.GetSingle(It.IsAny<string>()))
                    .Returns<string>(nameOrId => _ranks.FirstOrDefault(r => r.Id == nameOrId || r.Name == nameOrId));
        return ranksContext;
    }

    private Mock<IAccountContext> BuildAccountContext()
    {
        var accountContext = new Mock<IAccountContext>();
        accountContext.Setup(x => x.Get()).Returns(_accounts);
        return accountContext;
    }

    private Mock<IUnitsContext> BuildUnitsContext()
    {
        var unitsContext = new Mock<IUnitsContext>();
        unitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(predicate => _units.Where(predicate));
        return unitsContext;
    }

    private Mock<IRanksService> BuildRanksService()
    {
        var ranksService = new Mock<IRanksService>();
        ranksService.Setup(x => x.IsSuperiorOrEqual(It.IsAny<string>(), It.IsAny<string>()))
                    .Returns<string, string>((a, b) =>
                        {
                            var rankA = _ranks.FirstOrDefault(r => r.Name == a);
                            var rankB = _ranks.FirstOrDefault(r => r.Name == b);
                            if (rankA == null || rankB == null) return false;
                            return rankA.Order >= rankB.Order;
                        }
                    );
        return ranksService;
    }

    private Mock<IDisplayNameService> BuildDisplayNameService()
    {
        var displayNameService = new Mock<IDisplayNameService>();
        displayNameService.Setup(x => x.GetDisplayName(It.IsAny<DomainAccount>()))
                          .Returns<DomainAccount>(a =>
                              {
                                  var rank = _ranks.FirstOrDefault(r => r.Name == a.Rank);
                                  return $"{rank?.Abbreviation ?? a.Rank}. {a.Lastname}.{a.Firstname[0]}";
                              }
                          );
        return displayNameService;
    }

    private static DomainAccount CreateAccount(
        string lastname,
        string firstname,
        string rank,
        string unitAssignment,
        string roleAssignment = null,
        Qualifications qualifications = null
    )
    {
        return new DomainAccount
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Firstname = firstname,
            Lastname = lastname,
            Rank = rank,
            UnitAssignment = unitAssignment,
            RoleAssignment = roleAssignment,
            Qualifications = qualifications ?? new Qualifications(),
            MembershipState = MembershipState.Member
        };
    }

    private static DomainUnit CreateUnit(
        string id,
        string name,
        string parent,
        string callsign,
        int order = 0,
        List<string> members = null,
        ChainOfCommand chainOfCommand = null,
        MissionPatchSettings missionPatchSettings = null
    )
    {
        return new DomainUnit
        {
            Id = id,
            Name = name,
            Parent = parent,
            Callsign = callsign,
            Branch = UnitBranch.Combat,
            Order = order,
            Members = members ?? [],
            ChainOfCommand = chainOfCommand ?? new ChainOfCommand(),
            MissionPatchSettings = missionPatchSettings
        };
    }
}
