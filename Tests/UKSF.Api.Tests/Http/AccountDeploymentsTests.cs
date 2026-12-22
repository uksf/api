using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class AccountDeploymentsTests : IAsyncLifetime
{
    private const string PlayerUid = "76561198000000001";
    private const string OtherUid = "76561198000000002";

    private const string EmptyRecord =
        """{"operations":0,"fieldHours":0,"lastDeployed":null,"mostPlayedMap":null,"mostPlayedCampaign":null,"campaigns":null,"attendance":[],"inField":{"accuracyPercent":null,"onFootMetres":0,"flownMetres":null,"timesWounded":0,"timesUnconscious":0,"explosivesPlaced":0}}""";

    private readonly string _deployed = ObjectId.GenerateNewId().ToString();
    private readonly string _neverDeployed = ObjectId.GenerateNewId().ToString();
    private readonly string _noSteam = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services => ApiHost.Replace(services, new Mock<IDisplayNameService>().Object));
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount { Id = _deployed, Steamname = PlayerUid },
                           new DomainAccount { Id = _neverDeployed, Steamname = "76561198000000003" },
                           new DomainAccount { Id = _noSteam }
                       ]
                   );
        await _host.Database.GetCollection<MissionSession>("missionSessions").InsertManyAsync([..Sessions()]);
        await _host.Database.GetCollection<PlayerMissionStats>("playerMissionStats").InsertManyAsync([..Stats()]);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static PlayerPresence Presence(string uid, DateTime connected, DateTime? disconnected) =>
        new()
        {
            Uid = uid,
            Connected = connected,
            Disconnected = disconnected
        };

    private static MissionSession[] Sessions() =>
    [
        new()
        {
            SessionId = "s1",
            Map = "Altis",
            MissionStarted = Utc(3, 3, 19),
            FirstBatchReceived = Utc(3, 3, 19),
            PlayerPresence = [Presence(PlayerUid, Utc(3, 3, 19), Utc(3, 3, 21, 30)), Presence(OtherUid, Utc(3, 3, 19), Utc(3, 3, 23))]
        },
        new()
        {
            SessionId = "s2",
            Map = "Altis",
            MissionStarted = Utc(3, 5, 19),
            MissionEnded = Utc(3, 5, 21, 15),
            FirstBatchReceived = Utc(3, 5, 19),
            PlayerPresence = [Presence(PlayerUid, Utc(3, 5, 19), Utc(3, 5, 20)), Presence(PlayerUid, Utc(3, 5, 20, 15), null)]
        },
        new()
        {
            SessionId = "s3",
            Map = "Altis",
            MissionStarted = Utc(3, 5, 22),
            FirstBatchReceived = Utc(3, 5, 22),
            PlayerPresence = [Presence(PlayerUid, Utc(3, 5, 22), Utc(3, 5, 22, 30))]
        },
        new()
        {
            SessionId = "legacy-s4",
            Map = "Tanoa",
            FirstBatchReceived = Utc(3, 12, 19)
        },
        new()
        {
            SessionId = "other-only",
            Map = "Malden",
            MissionStarted = Utc(4, 1, 19),
            FirstBatchReceived = Utc(4, 1, 19)
        }
    ];

    private static PlayerMissionStats[] Stats() =>
    [
        new()
        {
            MissionSessionId = "s1",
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
            MissionSessionId = "s2",
            PlayerUid = PlayerUid,
            BallisticShots = 50,
            BallisticHits = 20,
            DistanceOnFoot = 2000,
            TimesWounded = 1,
            ExplosivesPlaced = 2
        },
        new() { MissionSessionId = "s3", PlayerUid = PlayerUid },
        new()
        {
            MissionSessionId = "legacy-s4",
            PlayerUid = PlayerUid,
            DistanceOnFoot = 500,
            TimesUnconscious = 1
        },
        new()
        {
            MissionSessionId = "s1",
            PlayerUid = OtherUid,
            BallisticShots = 10,
            BallisticHits = 10,
            TimesWounded = 9
        },
        new()
        {
            MissionSessionId = "other-only",
            PlayerUid = OtherUid,
            DistanceOnFoot = 9999
        }
    ];

    private async Task<(HttpStatusCode Status, string Body)> Read(string accountId, string callerId, params string[] roles)
    {
        var response = await _host.As(callerId, roles).GetAsync($"/accounts/{accountId}/deployments");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_member_reads_their_own_record_derived_from_their_sessions()
    {
        var (status, body) = await Read(_deployed, _deployed, Permissions.Member);

        status.Should().Be(HttpStatusCode.OK);
        body.Should()
            .Be(
                """{"operations":4,"fieldHours":null,"lastDeployed":"2026-03-12T19:00:00Z","mostPlayedMap":"Altis","mostPlayedCampaign":null,"campaigns":null,"attendance":[{"week":"2026-03-02","nights":2},{"week":"2026-03-09","nights":1}],"inField":{"accuracyPercent":null,"onFootMetres":4000.5,"flownMetres":null,"timesWounded":3,"timesUnconscious":2,"explosivesPlaced":3}}"""
            );
    }

    [Fact]
    public async Task Command_reads_another_members_record()
    {
        var (status, body) = await Read(_deployed, ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("\"operations\":4");
    }

    [Fact]
    public async Task Another_member_is_forbidden_without_reading_stats()
    {
        _host.ClearCommands();

        var (status, _) = await Read(_deployed, _neverDeployed, Permissions.Member);

        status.Should().Be(HttpStatusCode.Forbidden);
        _host.CommandCount("find", "playerMissionStats").Should().Be(0);
    }

    [Fact]
    public async Task Another_member_asking_for_a_missing_account_is_forbidden_without_reading()
    {
        _host.ClearCommands();

        var (status, _) = await Read(ObjectId.GenerateNewId().ToString(), _neverDeployed, Permissions.Member);

        status.Should().Be(HttpStatusCode.Forbidden);
        _host.CommandCount("find", "accounts").Should().Be(0);
    }

    [Fact]
    public async Task A_member_with_no_sessions_gets_an_empty_record()
    {
        var (status, body) = await Read(_neverDeployed, _neverDeployed, Permissions.Member);

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Be(EmptyRecord);
    }

    [Fact]
    public async Task A_member_without_a_steam_id_gets_an_empty_record()
    {
        var (status, body) = await Read(_noSteam, _noSteam, Permissions.Member);

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Be(EmptyRecord);
    }

    [Fact]
    public async Task Ids_are_canonicalized_and_malformed_ids_rejected()
    {
        var (status, body) = await Read(_deployed.ToUpperInvariant(), _deployed, Permissions.Member);
        var (normalStatus, normalBody) = await Read(_deployed, _deployed, Permissions.Member);
        status.Should().Be(HttpStatusCode.OK);
        normalStatus.Should().Be(HttpStatusCode.OK);
        body.Should().Be(normalBody);
        (await Read(_deployed.ToUpperInvariant(), _neverDeployed, Permissions.Member)).Status.Should().Be(HttpStatusCode.Forbidden);
        _host.ClearCommands();
        (await Read("invalid", _deployed, Permissions.Member, Permissions.Command)).Status.Should().Be(HttpStatusCode.BadRequest);
        _host.CommandCount("find", "accounts").Should().Be(0);
        _host.CommandCount("find", "playerMissionStats").Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_account_is_not_found()
    {
        var (status, _) = await Read(ObjectId.GenerateNewId().ToString(), ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);

        status.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Stats_are_read_by_player_through_the_player_index()
    {
        await new MissionStatsIndexes(_host.Database, new Mock<IUksfLogger>().Object).StartAsync(CancellationToken.None);
        _host.ClearCommands();

        await Read(_deployed, _deployed, Permissions.Member);

        var find = _host.LastCommand("find", "playerMissionStats");
        find["filter"].Should().Be(new BsonDocument("playerUid", PlayerUid));
        var sessionFind = _host.LastCommand("find", "missionSessions");
        var statsExplain = await _host.Database.RunCommandAsync<BsonDocument>(
            new BsonDocument
            {
                ["explain"] = new BsonDocument
                {
                    ["find"] = "playerMissionStats",
                    ["filter"] = find["filter"],
                    ["projection"] = find["projection"]
                }
            }
        );
        var sessionsExplain = await _host.Database.RunCommandAsync<BsonDocument>(
            new BsonDocument
            {
                ["explain"] = new BsonDocument
                {
                    ["find"] = "missionSessions",
                    ["filter"] = sessionFind["filter"],
                    ["projection"] = sessionFind["projection"]
                }
            }
        );
        statsExplain["queryPlanner"]["winningPlan"].ToJson().Should().Contain("\"indexName\" : \"ix_playerUid\"");
        sessionsExplain["queryPlanner"]["winningPlan"].ToJson().Should().Contain("\"indexName\" : \"ix_sessionId\"");
        _host.CommandCount("find", "playerMissionStats").Should().Be(1);
        _host.CommandCount("find", "missionSessions").Should().Be(1);
    }
}
