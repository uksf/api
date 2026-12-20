using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Models;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaMissions.Tests.Helpers;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public partial class PatchDataBuilderTests
{
    [Fact]
    public void Build_MedicQualifiedMembersHaveIsMedicTrue()
    {
        var g11 = GetUnit("Guardian 1-1");
        g11.Slots.Single(p => p.DisplayName == "Cpl. Bravo.J").IsMedic.Should().BeTrue();
    }

    [Fact]
    public void Build_NonMedicMembersHaveIsMedicFalse()
    {
        var g11 = GetUnit("Guardian 1-1");
        g11.Slots.Single(p => p.DisplayName == "Sgt. Alpha.T").IsMedic.Should().BeFalse();
        g11.Slots.Single(p => p.DisplayName == "Pte. Charlie.B").IsMedic.Should().BeFalse();
    }

    [Fact]
    public void Build_SlotsOrderedByCocPriorityThenRankThenName()
    {
        var sfsg = GetUnit("SFSG");
        var names = sfsg.Slots.Select(p => p.DisplayName).ToList();
        names[0].Should().Be("Maj. Smith.J");
        names[1].Should().Be("WO2. Jones.D");
    }

    [Fact]
    public void Build_SlotsOrderedByRankAscendingWhenNoCocPriority()
    {
        var g11 = GetUnit("Guardian 1-1");
        var names = g11.Slots.Select(p => p.DisplayName).ToList();
        var sgtIndex = names.IndexOf("Sgt. Alpha.T");
        var pteIndex = names.IndexOf("Pte. Charlie.B");
        var cplIndex = names.IndexOf("Cpl. Bravo.J");

        sgtIndex.Should().Be(0, "SgtAlpha has CoC priority and sorts first");
        pteIndex.Should().BeLessThan(cplIndex, "Private rank (order 1) sorts before Corporal rank (order 2)");
    }

    [Fact]
    public void Build_AllSlotsInUnitHaveUnitCallsign()
    {
        var jsfaw = GetUnit("Joint Special Forces Aviation Wing");
        jsfaw.Slots.Should().OnlyContain(p => p.Callsign == "JSFAW");
    }

    [Fact]
    public void Build_GuardianSlotsHaveGuardianSquadCallsign()
    {
        var g11 = GetUnit("Guardian 1-1");
        g11.Slots.Should().OnlyContain(p => p.Callsign == "Kestrel");
    }

    [Fact]
    public void Build_PlayerRankMatchesDomainRank()
    {
        var sfsg = GetUnit("SFSG");
        sfsg.Slots.Single(p => p.DisplayName == "Maj. Smith.J").Rank.Should().Be(_testData.RankMajor);
        sfsg.Slots.Single(p => p.DisplayName == "WO2. Jones.D").Rank.Should().Be(_testData.RankWo2);
    }

    [Fact]
    public void Build_DisplayNamesFormattedCorrectly()
    {
        var sfsg = GetUnit("SFSG");
        sfsg.Slots.Should().Contain(p => p.DisplayName == "Maj. Smith.J");
        sfsg.Slots.Should().Contain(p => p.DisplayName == "WO2. Jones.D");

        var g11 = GetUnit("Guardian 1-1");
        g11.Slots.Should().Contain(p => p.DisplayName == "Sgt. Alpha.T");
        g11.Slots.Should().Contain(p => p.DisplayName == "Cpl. Bravo.J");
        g11.Slots.Should().Contain(p => p.DisplayName == "Pte. Charlie.B");
    }

    [Fact]
    public void Build_PatchUnitSourceReferencesOriginalDomainUnit()
    {
        GetUnit("SFSG").Source.Should().BeSameAs(_testData.UnitSfsg);
        GetUnit("Guardian 1-1").Source.Should().BeSameAs(_testData.UnitGuardian11);
        GetUnit("Joint Special Forces Aviation Wing").Source.Should().BeSameAs(_testData.UnitJsfaw);
    }
}
