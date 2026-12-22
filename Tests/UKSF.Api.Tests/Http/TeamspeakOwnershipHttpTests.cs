using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class TeamspeakOwnershipHttpTests : IAsyncLifetime
{
    private const string TargetEmail = "target-ts-9c2d@uksf.test";
    private const string TargetNote = "note-ts-9c2d";
    private const string TargetDiscord = "discord-ts-9c2d";
    private const string TargetPassword = "password-ts-9c2d";
    private const string CallerEmail = "caller-ts-9c2d@uksf.test";
    private const int TeamspeakId = 77119384;

    private readonly string _callerId = ObjectId.GenerateNewId().ToString();
    private readonly string _targetId = ObjectId.GenerateNewId().ToString();
    private readonly string _codeId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton<IAccountMapper, AccountMapper>();
                services.AddSingleton<IConfirmationCodeContext, ConfirmationCodeContext>();
                services.AddSingleton<IConfirmationCodeService, ConfirmationCodeService>();
                services.AddSingleton<IConnectTeamspeakIdToAccountCommand, ConnectTeamspeakIdToAccountCommand>();
                services.AddMock<INotificationsService>();
                services.AddMock<ISchedulerService>();
            }
        );
        await Accounts()
            .InsertManyAsync(
                [
                    new DomainAccount
                    {
                        Id = _targetId,
                        Email = TargetEmail,
                        Password = TargetPassword,
                        DiscordId = TargetDiscord,
                        Firstname = "Target",
                        Lastname = "Account",
                        Settings = new AccountSettings { NotificationsEmail = false, Sr1Enabled = false },
                        ServiceRecord = [new ServiceRecordEntry { Occurence = "Joined", Notes = TargetNote }]
                    },
                    new DomainAccount
                    {
                        Id = _callerId,
                        Email = CallerEmail,
                        Firstname = "Caller",
                        Lastname = "Account"
                    }
                ]
            );
        await _host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes")
                   .InsertOneAsync(new DomainConfirmationCode { Id = _codeId, Value = TeamspeakId.ToString() });
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData(Permissions.Member)]
    [InlineData(Permissions.Admin)]
    public async Task A_valid_code_for_another_account_does_not_write_or_disclose(string role)
    {
        var response = await _host.As(_callerId, role).PostAsJsonAsync($"/accounts/{_targetId}/teamspeak/{TeamspeakId}", new { code = _codeId });
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        body.Should().NotContain(TargetEmail, $"denial disclosed {TargetEmail}");
        body.Should().NotContain(TargetNote, $"denial disclosed {TargetNote}");
        body.Should().NotContain(TargetDiscord, $"denial disclosed {TargetDiscord}");
        body.Should().NotContain(TargetPassword, $"denial disclosed {TargetPassword}");
        (await Stored(_targetId)).TeamspeakIdentities.Should().BeNull();
        (await Codes().Find(x => x.Id == _codeId).SingleAsync()).Value.Should().Be(TeamspeakId.ToString());
    }

    [Fact]
    public async Task The_owner_links_their_own_identity_without_an_account_body()
    {
        var response = await _host.As(_callerId, Permissions.Member).PostAsJsonAsync($"/accounts/{_callerId}/teamspeak/{TeamspeakId}", new { code = _codeId });
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, body);
        body.Should().NotContain(CallerEmail, $"link response disclosed {CallerEmail}");
        (await Stored(_callerId)).TeamspeakIdentities.Should().Contain(TeamspeakId);
    }

    [Fact]
    public async Task A_wrong_code_does_not_link_the_owner()
    {
        var response = await _host.As(_callerId, Permissions.Member)
                                  .PostAsJsonAsync($"/accounts/{_callerId}/teamspeak/{TeamspeakId}", new { code = ObjectId.GenerateNewId().ToString() });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Stored(_callerId)).TeamspeakIdentities.Should().BeNull();
    }

    private IMongoCollection<DomainAccount> Accounts() => _host.Database.GetCollection<DomainAccount>("accounts");

    private IMongoCollection<DomainConfirmationCode> Codes() => _host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes");

    private async Task<DomainAccount> Stored(string id) => await Accounts().Find(x => x.Id == id).SingleAsync();
}
