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
    public DomainRank RankRecruit { get; }
    public DomainRank RankPrivate { get; }
    public DomainRank RankCorporal { get; }
    public DomainRank RankSergeant { get; }
    public DomainRank RankWo2 { get; }
    public DomainRank RankMajor { get; }

    public DomainUnit UnitUksf { get; }
    public DomainUnit UnitSfsg { get; }
    public DomainUnit UnitGuardian11 { get; }
    public DomainUnit UnitGuardian12 { get; }
    public DomainUnit UnitGuardian13 { get; }
    public DomainUnit UnitGuardian1R { get; }
    public DomainUnit UnitJsfaw { get; }
    public DomainUnit UnitCombatReady { get; }
    public DomainUnit UnitRafCranwell { get; }
    public DomainUnit UnitSniperPlatoon { get; }
    public DomainUnit UnitMedicalRegiment { get; }
    public DomainUnit UnitEmpty { get; }

    public DomainAccount MajSmith { get; }
    public DomainAccount Wo2Jones { get; }
    public DomainAccount SgtAlpha { get; }
    public DomainAccount CplBravo { get; }
    public DomainAccount PteCharlie { get; }
    public DomainAccount PilotDelta { get; }
    public DomainAccount PilotEcho { get; }
    public DomainAccount PilotFoxtrot { get; }
    public DomainAccount SniperGolf { get; }
    public DomainAccount MedicHotel { get; }

    private readonly List<DomainRank> _ranks;
    private readonly List<DomainAccount> _accounts;
    private readonly List<DomainUnit> _units;

    public TestPatchDataBuilder()
    {
        RankRecruit = new DomainRank
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Recruit",
            Abbreviation = "Rec",
            Order = 0
        };
        RankPrivate = new DomainRank
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Private",
            Abbreviation = "Pte",
            Order = 1
        };
        RankCorporal = new DomainRank
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Corporal",
            Abbreviation = "Cpl",
            Order = 2
        };
        RankSergeant = new DomainRank
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Sergeant",
            Abbreviation = "Sgt",
            Order = 3
        };
        RankWo2 = new DomainRank
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "WO2",
            Abbreviation = "WO2",
            Order = 4
        };
        RankMajor = new DomainRank
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Major",
            Abbreviation = "Maj",
            Order = 5
        };
        _ranks = [RankRecruit, RankPrivate, RankCorporal, RankSergeant, RankWo2, RankMajor];

        MajSmith = CreateAccount("Smith", "John", "Major", "SFSG", qualifications: new Qualifications { Engineer = true });
        Wo2Jones = CreateAccount("Jones", "Dave", "WO2", "SFSG", qualifications: new Qualifications { Engineer = true });
        SgtAlpha = CreateAccount("Alpha", "Tom", "Sergeant", "Guardian 1-1");
        CplBravo = CreateAccount("Bravo", "Jim", "Corporal", "Guardian 1-1", qualifications: new Qualifications { Medic = true });
        PteCharlie = CreateAccount("Charlie", "Ben", "Private", "Guardian 1-1");
        PilotDelta = CreateAccount("Delta", "Sam", "Corporal", "Joint Special Forces Aviation Wing");
        PilotEcho = CreateAccount("Echo", "Dan", "Private", "Joint Special Forces Aviation Wing");
        PilotFoxtrot = CreateAccount("Foxtrot", "Max", "Private", "Combat Ready");
        SniperGolf = CreateAccount("Golf", "Ash", "Corporal", "Sniper Platoon");
        MedicHotel = CreateAccount("Hotel", "Ray", "Corporal", "3 Medical Regiment");
        _accounts = [MajSmith, Wo2Jones, SgtAlpha, CplBravo, PteCharlie, PilotDelta, PilotEcho, PilotFoxtrot, SniperGolf, MedicHotel];

        UnitUksf = CreateUnit("5a42835b55d6109bf0b081bd", "UKSF", ObjectId.Empty.ToString(), "UKSF", order: 0);
        UnitSfsg = CreateUnit(
            ObjectId.GenerateNewId().ToString(),
            "SFSG",
            UnitUksf.Id,
            "Guardian",
            order: 0,
            chainOfCommand: new ChainOfCommand { First = MajSmith.Id, Nco = Wo2Jones.Id },
            members: [MajSmith.Id, Wo2Jones.Id]
        );
        UnitGuardian11 = CreateUnit(
            "5bbbb9645eb3a4170c488b36",
            "Guardian 1-1",
            UnitSfsg.Id,
            "Kestrel",
            order: 0,
            members: [SgtAlpha.Id, CplBravo.Id, PteCharlie.Id],
            chainOfCommand: new ChainOfCommand { First = SgtAlpha.Id },
            missionPatchSettings: new MissionPatchSettings
            {
                MinSlots = 12,
                FillerName = "Reserve",
                FillerRank = "Recruit",
                KeepWhenEmpty = true
            }
        );
        UnitGuardian12 = CreateUnit(
            "5bbbbdab5eb3a4170c488f2e",
            "Guardian 1-2",
            UnitSfsg.Id,
            "Raider",
            order: 1,
            missionPatchSettings: new MissionPatchSettings
            {
                MinSlots = 12,
                FillerName = "Reserve",
                FillerRank = "Recruit",
                KeepWhenEmpty = true
            }
        );
        UnitGuardian13 = CreateUnit(
            "5bbbbe365eb3a4170c488f30",
            "Guardian 1-3",
            UnitSfsg.Id,
            "Claymore",
            order: 2,
            missionPatchSettings: new MissionPatchSettings
            {
                MinSlots = 12,
                FillerName = "Reserve",
                FillerRank = "Recruit",
                KeepWhenEmpty = true
            }
        );
        UnitGuardian1R = CreateUnit(
            "5ad748e0de5d414f4c4055e0",
            "Guardian 1-R",
            UnitSfsg.Id,
            "Reserves",
            order: 3,
            missionPatchSettings: new MissionPatchSettings
            {
                MinSlots = 10,
                FillerName = "Reserve",
                FillerRank = "Recruit",
                KeepWhenEmpty = true
            }
        );
        UnitJsfaw = CreateUnit(
            "5a435eea905d47336442c75a",
            "Joint Special Forces Aviation Wing",
            UnitUksf.Id,
            "Hawk",
            order: 1,
            members: [PilotDelta.Id, PilotEcho.Id],
            missionPatchSettings: new MissionPatchSettings { ObjectClassOverride = "UKSF_B_Pilot", CallsignOverride = "JSFAW" }
        );
        UnitCombatReady = CreateUnit(
            "5fe39de7815f5f03801134f7",
            "Combat Ready",
            UnitJsfaw.Id,
            "",
            order: 0,
            members: [PilotFoxtrot.Id],
            missionPatchSettings: new MissionPatchSettings { MergeIntoParent = true, ObjectClassOverride = "UKSF_B_Pilot" }
        );
        UnitRafCranwell = CreateUnit(
            "5a848590eab14d12cc7fa618",
            "RAF Cranwell",
            UnitJsfaw.Id,
            "RAF Cranwell",
            order: 1,
            missionPatchSettings: new MissionPatchSettings { ObjectClassOverride = "UKSF_B_Pilot" }
        );
        UnitSniperPlatoon = CreateUnit(
            "5a68b28e196530164c9b4fed",
            "Sniper Platoon",
            UnitUksf.Id,
            "Sniper Platoon",
            order: 2,
            members: [SniperGolf.Id],
            missionPatchSettings: new MissionPatchSettings
            {
                MinSlots = 3,
                FillerName = "Sniper",
                FillerRank = "Private",
                ObjectClassOverride = "UKSF_B_Sniper"
            }
        );
        UnitMedicalRegiment = CreateUnit(
            "5b9123ca7a6c1f0e9875601c",
            "3 Medical Regiment",
            UnitUksf.Id,
            "3 Medical Regiment",
            order: 3,
            members: [MedicHotel.Id],
            missionPatchSettings: new MissionPatchSettings { ObjectClassOverride = "UKSF_B_Medic" }
        );
        UnitEmpty = CreateUnit(ObjectId.GenerateNewId().ToString(), "Empty Unit", UnitUksf.Id, "", order: 4);

        _units =
        [
            UnitUksf, UnitSfsg, UnitGuardian11, UnitGuardian12, UnitGuardian13, UnitGuardian1R,
            UnitJsfaw, UnitCombatReady, UnitRafCranwell, UnitSniperPlatoon, UnitMedicalRegiment, UnitEmpty
        ];
    }
}
