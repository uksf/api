using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class ApplicationOwnershipTests : IAsyncLifetime
{
    private const string StoredExperience = "zx-stored-experience";
    private readonly string _callerId = ObjectId.GenerateNewId().ToString();
    private readonly string _otherId = ObjectId.GenerateNewId().ToString();
    private readonly string _waitingId = ObjectId.GenerateNewId().ToString();
    private Mock<ICreateApplicationCommand> _create;
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                _create = services.AddMock<ICreateApplicationCommand>();
                services.AddMock<INotificationsService>();
            }
        );
        await Accounts()
            .InsertManyAsync(
                [
                    new DomainAccount { Id = _callerId, ArmaExperience = StoredExperience },
                    new DomainAccount { Id = _otherId, ArmaExperience = StoredExperience },
                    new DomainAccount
                    {
                        Id = _waitingId,
                        ArmaExperience = StoredExperience,
                        Application = new DomainApplication { State = ApplicationState.Waiting, Recruiter = ObjectId.GenerateNewId().ToString() }
                    }
                ]
            );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private IMongoCollection<DomainAccount> Accounts() => _host.Database.GetCollection<DomainAccount>("accounts");

    private async Task<DomainAccount> Stored(string id) => await Accounts().Find(x => x.Id == id).SingleAsync();

    [Fact]
    public async Task Creating_an_application_for_another_account_is_denied_and_runs_no_create()
    {
        var response = await _host.As(_callerId, Permissions.Confirmed).PostAsJsonAsync($"/accounts/{_otherId}/application", new { armaExperience = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _create.Verify(x => x.ExecuteAsync(It.IsAny<string>(), It.IsAny<Account>()), Times.Never);
    }

    [Fact]
    public async Task Updating_another_accounts_waiting_application_is_denied_and_writes_nothing()
    {
        var response = await _host.As(_callerId, Permissions.Confirmed)
                                  .PutAsJsonAsync($"/accounts/{_waitingId}/application", new { armaExperience = "zx-overwrite" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Stored(_waitingId)).ArmaExperience.Should().Be(StoredExperience);
    }

    [Fact]
    public async Task The_owner_can_create_and_update_their_own_application()
    {
        var create = await _host.As(_callerId, Permissions.Confirmed).PostAsJsonAsync($"/accounts/{_callerId}/application", new { armaExperience = "x" });
        var update = await _host.As(_waitingId, Permissions.Confirmed)
                                .PutAsJsonAsync($"/accounts/{_waitingId}/application", new { armaExperience = "zx-own-edit" });

        create.StatusCode.Should().Be(HttpStatusCode.OK);
        _create.Verify(x => x.ExecuteAsync(_callerId, It.IsAny<Account>()), Times.Once);
        update.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Stored(_waitingId)).ArmaExperience.Should().Be("zx-own-edit");
    }
}
