using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class AccountQualificationsReadTests : IAsyncLifetime
{
    private readonly string _engineer = ObjectId.GenerateNewId().ToString();
    private readonly string _unqualified = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, new Mock<IQualificationsUpdateCommand>().Object);
                ApiHost.Replace(services, new Mock<IDisplayNameService>().Object);
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount { Id = _engineer, Qualifications = new Qualifications { Engineer = true, Medic = false } },
                           new DomainAccount { Id = _unqualified }
                       ]
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task A_member_reads_their_own_qualifications()
    {
        var response = await _host.As(_engineer, Permissions.Member).GetAsync($"/accounts/{_engineer}/qualifications");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("""{"engineer":true,"medic":false}""");
    }

    [Fact]
    public async Task Command_reads_another_members_qualifications()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command)
                                  .GetAsync($"/accounts/{_unqualified}/qualifications");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("""{"engineer":false,"medic":false}""");
    }

    [Fact]
    public async Task Another_member_is_forbidden()
    {
        var response = await _host.As(_unqualified, Permissions.Member).GetAsync($"/accounts/{_engineer}/qualifications");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_member_asking_for_a_missing_account_is_forbidden_without_reading()
    {
        _host.ClearCommands();

        var response = await _host.As(_unqualified, Permissions.Member).GetAsync($"/accounts/{ObjectId.GenerateNewId()}/qualifications");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.CommandCount("find", "accounts").Should().Be(0);
    }

    [Fact]
    public async Task Ids_are_canonicalized_and_malformed_ids_rejected()
    {
        var self = _host.As(_engineer, Permissions.Member);
        var upper = await self.GetAsync($"/accounts/{_engineer.ToUpperInvariant()}/qualifications");
        upper.StatusCode.Should().Be(HttpStatusCode.OK);
        (await upper.Content.ReadAsStringAsync()).Should().Be("""{"engineer":true,"medic":false}""");
        (await self.GetAsync($"/accounts/{_unqualified.ToUpperInvariant()}/qualifications")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.ClearCommands();
        var command = _host.As(_engineer, Permissions.Member, Permissions.Command);
        (await command.GetAsync("/accounts/invalid/qualifications")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _host.CommandCount("find", "accounts").Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_account_is_not_found()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command)
                                  .GetAsync($"/accounts/{ObjectId.GenerateNewId()}/qualifications");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
