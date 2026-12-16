using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class RecruitmentProjectionHttpTests : IAsyncLifetime
{
    private const string WaitingDiscord = "discord-wait-7f3a";
    private const string WaitingNote = "note-wait-7f3a";
    private const string WaitingPassword = "password-wait-7f3a";
    private const string WaitingEmail = "wait-7f3a@uksf.test";
    private const string WaitingBackground = "background-wait-7f3a";
    private const string WaitingRole = "role-wait-7f3a";
    private const string WaitingSteam = "steam-wait-7f3a";
    private const int WaitingTeamspeak = 91827364;
    private const string CompletedDiscord = "discord-done-8e4b";
    private const string CompletedNote = "note-done-8e4b";
    private const string CompletedPassword = "password-done-8e4b";
    private const string CompletedEmail = "done-8e4b@uksf.test";
    private const int CompletedTeamspeak = 91827365;
    private static readonly DateTime WaitingDob = new(1994, 6, 17, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime CompletedDob = new(1988, 2, 3, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _ownerId = ObjectId.GenerateNewId().ToString();
    private readonly string _completedId = ObjectId.GenerateNewId().ToString();
    private readonly string _recruiterId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(true);
        variables.Setup(x => x.GetVariable("RECRUITMENT_ENTRY_AGE")).Returns(new DomainVariableItem { Key = "RECRUITMENT_ENTRY_AGE", Item = 18 });
        _host = await ApiHost.Start(
            services =>
            {
                ApiHost.Replace(services, variables.Object);
                services.AddSingleton<IAccountMapper, AccountMapper>();
                services.AddSingleton<IRecruitmentService, RecruitmentService>();
                services.AddSingleton<ICompletedApplicationMapper, CompletedApplicationMapper>();
                services.AddSingleton<IGetCompletedApplicationsPagedQueryHandler, GetCompletedApplicationsPagedQueryHandler>();
                services.AddMock<INotificationsService>();
                services.AddMock<IUnitsContext>();
                services.AddMock<IRanksService>();
                services.AddMock<IAccountService>();
                services.AddMock<ISendTemplatedEmailCommand>();
                services.AddMock<ILoginService>();
                services.AddMock<IPasskeyService>();
                services.AddMock<IPasskeyContext>();
            },
            true
        );
        await Accounts()
            .InsertManyAsync(
                [
                    Applicant(
                        _ownerId,
                        "Zxwait",
                        WaitingEmail,
                        WaitingDob,
                        WaitingDiscord,
                        WaitingNote,
                        WaitingPassword,
                        WaitingTeamspeak,
                        WaitingSteam,
                        WaitingBackground,
                        ApplicationState.Waiting
                    ),
                    Applicant(
                        _completedId,
                        "Zxdone",
                        CompletedEmail,
                        CompletedDob,
                        CompletedDiscord,
                        CompletedNote,
                        CompletedPassword,
                        CompletedTeamspeak,
                        "steam-done-8e4b",
                        "background-done-8e4b",
                        ApplicationState.Accepted
                    ),
                    new DomainAccount
                    {
                        Id = _recruiterId,
                        Firstname = "Riley",
                        Lastname = "Quinn"
                    }
                ]
            );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Active_applications_keep_contact_fields_and_omit_private_account_values()
    {
        var response = await _host.As(_recruiterId, Permissions.Recruiter).GetAsync("/recruitment/applications/active");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain(WaitingEmail);
        body.Should().Contain("Zxwait");
        body.Should().Contain($"https://steamcommunity.com/profiles/{WaitingSteam}");
        Absent(
            body,
            WaitingDiscord,
            WaitingNote,
            WaitingPassword,
            WaitingTeamspeak,
            WaitingDob,
            "settings",
            "discordId",
            "teamspeakIdentities",
            "serviceRecord",
            "steamname"
        );
        await OwnerStillSeesPrivateAccount();
    }

    [Fact]
    public async Task Completed_applications_keep_outcome_fields_and_omit_private_account_values()
    {
        var response = await _host.As(_recruiterId, Permissions.Recruiter).GetAsync("/recruitment/applications/completed?page=1&pageSize=15");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain("Zxdone");
        body.Should().Contain("2024-03-20");
        Absent(
            body,
            CompletedDiscord,
            CompletedNote,
            CompletedPassword,
            CompletedTeamspeak,
            CompletedDob,
            "settings",
            "discordId",
            "teamspeakIdentities",
            "serviceRecord",
            "steamname"
        );
        await OwnerStillSeesPrivateAccount();
    }

    [Fact]
    public async Task Recruiter_detail_keeps_application_fields_and_omits_private_account_values()
    {
        var response = await _host.As(_recruiterId, Permissions.Recruiter).GetAsync($"/recruitment/applications/{_ownerId}");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain(WaitingEmail);
        body.Should().Contain(WaitingBackground);
        body.Should().Contain(WaitingRole);
        body.Should().Contain("1994-06-17");
        Absent(
            body,
            WaitingDiscord,
            WaitingNote,
            WaitingPassword,
            WaitingTeamspeak,
            "settings",
            "discordId",
            "teamspeakIdentities",
            "serviceRecord",
            "steamname"
        );
        await OwnerStillSeesPrivateAccount();
    }

    [Fact]
    public async Task Application_owner_detail_keeps_application_fields_and_omits_private_account_values()
    {
        var response = await _host.As(_ownerId, Permissions.Confirmed).GetAsync($"/recruitment/applications/{_ownerId}");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain(WaitingEmail);
        body.Should().Contain(WaitingBackground);
        body.Should().Contain("1994-06-17");
        Absent(
            body,
            WaitingDiscord,
            WaitingNote,
            WaitingPassword,
            WaitingTeamspeak,
            "settings",
            "discordId",
            "teamspeakIdentities",
            "serviceRecord",
            "steamname"
        );
        await OwnerStillSeesPrivateAccount();
    }

    private async Task OwnerStillSeesPrivateAccount()
    {
        var response = await _host.As(_ownerId, Permissions.Confirmed).GetAsync($"/accounts/{_ownerId}");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain(WaitingNote, "cached service note was cleared");
        body.Should().Contain(WaitingDiscord, "cached discord id was cleared");
        body.Should().Contain("1994-06-17", "cached date of birth was cleared");
        body.Should().Contain(WaitingTeamspeak.ToString(), "cached teamspeak id was cleared");
        body.Should().Contain("sr1Enabled", "cached settings were cleared");
        (await Accounts().Find(x => x.Id == _ownerId).SingleAsync()).Password.Should().Be(WaitingPassword);
    }

    private static void Absent(string body, params object[] markers)
    {
        foreach (var marker in markers)
        {
            var text = marker is DateTime date ? date.ToString("yyyy-MM-dd") : marker.ToString();
            body.Should().NotContain(text, $"response leaked {text}");
        }
    }

    private IMongoCollection<DomainAccount> Accounts() => _host.Database.GetCollection<DomainAccount>("accounts");

    private DomainAccount Applicant(
        string id,
        string lastname,
        string email,
        DateTime dob,
        string discord,
        string note,
        string password,
        int teamspeak,
        string steam,
        string background,
        ApplicationState state
    )
    {
        return new DomainAccount
        {
            Id = id,
            Firstname = "Taylor",
            Lastname = lastname,
            Email = email,
            Password = password,
            Dob = dob,
            DiscordId = discord,
            Steamname = steam,
            Nation = "GBR",
            Background = background,
            ArmaExperience = $"arma-{lastname}",
            UnitsExperience = $"units-{lastname}",
            MilitaryExperience = true,
            Reference = $"reference-{lastname}",
            RolePreferences = [WaitingRole],
            MembershipState = MembershipState.Confirmed,
            Settings = new AccountSettings
            {
                NotificationsEmail = false,
                NotificationsTeamspeak = false,
                Sr1Enabled = false
            },
            TeamspeakIdentities = [teamspeak],
            ServiceRecord =
            [
                new ServiceRecordEntry
                {
                    Occurence = "Applied",
                    Notes = note,
                    Timestamp = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc)
                }
            ],
            Application = new DomainApplication
            {
                State = state,
                Recruiter = _recruiterId,
                DateCreated = new DateTime(2024, 3, 11, 0, 0, 0, DateTimeKind.Utc),
                DateAccepted = new DateTime(2024, 3, 20, 0, 0, 0, DateTimeKind.Utc),
                ApplicationCommentThread = ObjectId.GenerateNewId().ToString(),
                RecruiterCommentThread = ObjectId.GenerateNewId().ToString()
            }
        };
    }
}
