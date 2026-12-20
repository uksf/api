using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Models;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.ArmaMissions.Tests.Helpers;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public partial class PatchDataBuilderTests
{
    private readonly TestPatchDataBuilder _testData = new();
    private readonly PatchDataBuilder _builder;
    private readonly MissionPatchContext _context = new();

    public PatchDataBuilderTests()
    {
        _builder = _testData.BuildPatchDataBuilder();
        _builder.Build(_context);
    }

    private PatchUnit GetUnit(string name)
    {
        return _context.PatchData.OrderedUnits.Single(u => u.Source.Name == name);
    }

    [Fact]
    public void Build_PopulatesAllRanks()
    {
        _context.PatchData.Ranks.Should().HaveCount(6);
        _context.PatchData.Ranks.Should()
                .ContainInOrder(
                    _testData.RankRecruit,
                    _testData.RankPrivate,
                    _testData.RankCorporal,
                    _testData.RankSergeant,
                    _testData.RankWo2,
                    _testData.RankMajor
                );
    }

    [Fact]
    public void Build_ProducesCorrectNumberOfOrderedUnits()
    {
        _context.PatchData.OrderedUnits.Should().HaveCount(8);
    }

    [Fact]
    public void Build_ProducesCorrectUnitOrder()
    {
        var names = _context.PatchData.OrderedUnits.Select(u => u.Source.Name).ToList();
        names.Should()
             .ContainInOrder(
                 "SFSG",
                 "Guardian 1-1",
                 "Guardian 1-2",
                 "Guardian 1-3",
                 "Guardian 1-R",
                 "Joint Special Forces Aviation Wing",
                 "Sniper Platoon",
                 "3 Medical Regiment"
             );
    }

    [Fact]
    public void Build_ExcludesUksfRootUnit()
    {
        _context.PatchData.OrderedUnits.Should().NotContain(u => u.Source.Name == "UKSF");
    }

    [Fact]
    public void Build_ExcludesCombatReadyUnit()
    {
        _context.PatchData.OrderedUnits.Should().NotContain(u => u.Source.Name == "Combat Ready");
    }

    [Fact]
    public void Build_ExcludesRafCranwellUnit()
    {
        _context.PatchData.OrderedUnits.Should().NotContain(u => u.Source.Name == "RAF Cranwell");
    }

    [Fact]
    public void Build_ExcludesEmptyUnit()
    {
        _context.PatchData.OrderedUnits.Should().NotContain(u => u.Source.Name == "Empty Unit");
    }

    [Fact]
    public void Build_SfsgHasCorrectCallsign()
    {
        var sfsg = GetUnit("SFSG");
        sfsg.Callsign.Should().Be("Guardian");
    }

    [Fact]
    public void Build_CallsignOverrideApplied()
    {
        var jsfaw = GetUnit("Joint Special Forces Aviation Wing");
        jsfaw.Callsign.Should().Be("JSFAW");
    }

    [Fact]
    public void Build_GuardianUnitsHaveCorrectCallsigns()
    {
        GetUnit("Guardian 1-1").Callsign.Should().Be("Kestrel");
        GetUnit("Guardian 1-2").Callsign.Should().Be("Raider");
        GetUnit("Guardian 1-3").Callsign.Should().Be("Claymore");
        GetUnit("Guardian 1-R").Callsign.Should().Be("Reserves");
    }

    [Fact]
    public void Build_KeepWhenEmptyUnitWithMembersFilledToMinSlots()
    {
        var g11 = GetUnit("Guardian 1-1");
        g11.Slots.Should().HaveCount(12);
    }

    [Fact]
    public void Build_KeepWhenEmptyUnitWithNoMembersFilledToMinSlots()
    {
        var g12 = GetUnit("Guardian 1-2");
        g12.Slots.Should().HaveCount(12);
    }

    [Fact]
    public void Build_KeepWhenEmptyUnitFillersHaveCorrectDisplayName()
    {
        var g11 = GetUnit("Guardian 1-1");
        var fillers = g11.Slots.Where(p => p.DisplayName == "Reserve").ToList();
        fillers.Should().HaveCount(9);
    }

    [Fact]
    public void Build_KeepWhenEmptyUnitFillersHaveRecruitRank()
    {
        var g12 = GetUnit("Guardian 1-2");
        g12.Slots.Should().OnlyContain(p => p.Rank == _testData.RankRecruit);
    }

    [Fact]
    public void Build_SniperPlatoonFilledToMinSlots()
    {
        var snipers = GetUnit("Sniper Platoon");
        snipers.Slots.Should().HaveCount(3);
    }

    [Fact]
    public void Build_SniperPlatoonFillersHaveCorrectNameAndRank()
    {
        var snipers = GetUnit("Sniper Platoon");
        var fillers = snipers.Slots.Where(p => p.DisplayName == "Sniper").ToList();
        fillers.Should().HaveCount(2);
        fillers.Should().OnlyContain(p => p.Rank == _testData.RankPrivate);
    }

    [Fact]
    public void Build_CombatReadyMembersMergedIntoJsfaw()
    {
        var jsfaw = GetUnit("Joint Special Forces Aviation Wing");
        jsfaw.Slots.Should().Contain(p => p.DisplayName == "Pte. Foxtrot.M");
    }

    [Fact]
    public void Build_JsfawContainsAllPilots()
    {
        var jsfaw = GetUnit("Joint Special Forces Aviation Wing");
        jsfaw.Slots.Should().Contain(p => p.DisplayName == "Cpl. Delta.S");
        jsfaw.Slots.Should().Contain(p => p.DisplayName == "Pte. Echo.D");
        jsfaw.Slots.Should().Contain(p => p.DisplayName == "Pte. Foxtrot.M");
    }

    [Fact]
    public void Build_ObjectClassOverrideMembersGetOverriddenClass()
    {
        var jsfaw = GetUnit("Joint Special Forces Aviation Wing");
        jsfaw.Slots.Should().OnlyContain(p => p.ObjectClass == "UKSF_B_Pilot");
    }

    [Fact]
    public void Build_SniperPlatoonMembersGetOverriddenSniperObjectClass()
    {
        var snipers = GetUnit("Sniper Platoon");
        snipers.Slots.Should().OnlyContain(p => p.ObjectClass == "UKSF_B_Sniper");
    }

    [Fact]
    public void Build_MedicalRegimentMembersGetOverriddenMedicObjectClass()
    {
        var medics = GetUnit("3 Medical Regiment");
        medics.Slots.Should().OnlyContain(p => p.ObjectClass == "UKSF_B_Medic");
    }

    [Fact]
    public void Build_MedicQualifiedMemberGetsMedicObjectClass()
    {
        var g11 = GetUnit("Guardian 1-1");
        var cplBravo = g11.Slots.Single(p => p.DisplayName == "Cpl. Bravo.J");
        cplBravo.ObjectClass.Should().Be("UKSF_B_Medic");
    }

    [Fact]
    public void Build_ChainOfCommandMembersGetSectionLeaderObjectClass()
    {
        var sfsg = GetUnit("SFSG");
        var majSmith = sfsg.Slots.Single(p => p.DisplayName == "Maj. Smith.J");
        majSmith.ObjectClass.Should().Be("UKSF_B_SectionLeader");

        var wo2Jones = sfsg.Slots.Single(p => p.DisplayName == "WO2. Jones.D");
        wo2Jones.ObjectClass.Should().Be("UKSF_B_SectionLeader");

        var g11 = GetUnit("Guardian 1-1");
        var sgtAlpha = g11.Slots.Single(p => p.DisplayName == "Sgt. Alpha.T");
        sgtAlpha.ObjectClass.Should().Be("UKSF_B_SectionLeader");
    }

    [Fact]
    public void Build_StandardMembersGetRiflemanObjectClass()
    {
        var g11 = GetUnit("Guardian 1-1");
        var pteCharlie = g11.Slots.Single(p => p.DisplayName == "Pte. Charlie.B");
        pteCharlie.ObjectClass.Should().Be("UKSF_B_Rifleman");
    }

    [Fact]
    public void Build_EngineerQualifiedMembersHaveIsEngineerTrue()
    {
        var sfsg = GetUnit("SFSG");
        sfsg.Slots.Single(p => p.DisplayName == "Maj. Smith.J").IsEngineer.Should().BeTrue();
        sfsg.Slots.Single(p => p.DisplayName == "WO2. Jones.D").IsEngineer.Should().BeTrue();
    }

    [Fact]
    public void Build_NonEngineerMembersHaveIsEngineerFalse()
    {
        var g11 = GetUnit("Guardian 1-1");
        g11.Slots.Single(p => p.DisplayName == "Sgt. Alpha.T").IsEngineer.Should().BeFalse();
        g11.Slots.Single(p => p.DisplayName == "Cpl. Bravo.J").IsEngineer.Should().BeFalse();
        g11.Slots.Single(p => p.DisplayName == "Pte. Charlie.B").IsEngineer.Should().BeFalse();
    }
}
