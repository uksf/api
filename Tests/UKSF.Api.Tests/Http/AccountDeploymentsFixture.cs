using System;
using System.Collections.Generic;
using System.Linq;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.Tests.Http;

public static class AccountDeploymentsFixture
{
    public const string PlayerUid = "76561198000000001";
    public const string OtherUid = "76561198000000002";

    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static PlayerPresence Presence(string uid, DateTime connected, DateTime? disconnected) =>
        new()
        {
            Uid = uid,
            Connected = connected,
            Disconnected = disconnected
        };

    private static List<PlayerPresence> Crowd(DateTime connected, params PlayerPresence[] presence) =>
        [..presence, ..Enumerable.Range(0, 10).Select(x => Presence($"crowd-{x}", connected, null))];

    private static MissionSession Session(string id, string map, DateTime started, DateTime ended, string server, List<PlayerPresence> presence) =>
        new()
        {
            SessionId = id,
            Map = map,
            Server = server,
            MissionStarted = started,
            MissionEnded = ended,
            FirstEventReceived = started,
            LastEventReceived = ended,
            PlayerPresence = presence
        };

    public static MissionSession[] Sessions() =>
    [
        Session(
            "op-one",
            "Altis",
            Utc(3, 7, 19),
            Utc(3, 7, 22),
            "Main",
            Crowd(Utc(3, 7, 19), Presence(PlayerUid, Utc(3, 7, 19), Utc(3, 7, 21, 30)), Presence(OtherUid, Utc(3, 7, 19), null))
        ),
        Session("op-two", "Tanoa", Utc(3, 14, 19, 15), Utc(3, 14, 20, 15), null, Crowd(Utc(3, 14, 19, 15), Presence(PlayerUid, Utc(3, 14, 19, 15), null))),
        Session(
            "op-two-after-restart",
            "Tanoa",
            Utc(3, 14, 20, 30),
            Utc(3, 14, 22, 30),
            null,
            Crowd(Utc(3, 14, 20, 30), Presence(PlayerUid, Utc(3, 14, 20, 30), null))
        ),
        Uncounted("wednesday-training", Utc(3, 18, 19), "Main"),
        Uncounted("saturday-afternoon-test", Utc(3, 21, 14), "Main"),
        Uncounted("rc-on-op-night", Utc(3, 21, 19), "RC"),
        Uncounted("dev-on-op-night", Utc(3, 21, 19), "Dev"),
        Session("solo-test-on-op-night", "Malden", Utc(3, 28, 19), Utc(3, 28, 20), "Main", [Presence(PlayerUid, Utc(3, 28, 19), null)])
    ];

    private static MissionSession Uncounted(string id, DateTime started, string server) =>
        Session(id, "Malden", started, started.AddHours(3), server, Crowd(started, Presence(PlayerUid, started, null)));

    public static PlayerMissionStats[] Stats() =>
    [
        new()
        {
            MissionSessionId = "op-one",
            PlayerUid = PlayerUid,
            TotalShots = 110,
            TotalHits = 140,
            BallisticShots = 100,
            BallisticHits = 30,
            DistanceOnFoot = 1500.5,
            DistanceInVehicle = 5000,
            TimesWounded = 2,
            TimesUnconscious = 1,
            ExplosivesPlaced = 1
        },
        new()
        {
            MissionSessionId = "op-two",
            PlayerUid = PlayerUid,
            BallisticShots = 50,
            BallisticHits = 20,
            DistanceOnFoot = 2000,
            TimesWounded = 1,
            ExplosivesPlaced = 2
        },
        new() { MissionSessionId = "op-two-after-restart", PlayerUid = PlayerUid },
        ..UncountedStats("wednesday-training", "saturday-afternoon-test", "rc-on-op-night", "dev-on-op-night", "solo-test-on-op-night"),
        new()
        {
            MissionSessionId = "op-one",
            PlayerUid = OtherUid,
            BallisticShots = 10,
            BallisticHits = 10,
            TimesWounded = 9
        }
    ];

    private static PlayerMissionStats[] UncountedStats(params string[] sessionIds) =>
    [
        ..sessionIds.Select(x => new PlayerMissionStats
            {
                MissionSessionId = x,
                PlayerUid = PlayerUid,
                DistanceOnFoot = 9999,
                TimesWounded = 9,
                TimesUnconscious = 9,
                ExplosivesPlaced = 9
            }
        )
    ];
}
