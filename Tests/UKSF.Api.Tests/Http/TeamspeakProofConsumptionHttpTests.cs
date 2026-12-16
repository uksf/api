using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class TeamspeakProofConsumptionHttpTests : IAsyncLifetime
{
    private const int Identity = 77119384;
    private const int OtherIdentity = 44021;

    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton<IConfirmationCodeContext, ConfirmationCodeContext>();
                services.AddSingleton<IConfirmationCodeService, ConfirmationCodeService>();
                services.AddSingleton<IConnectTeamspeakIdToAccountCommand, ConnectTeamspeakIdToAccountCommand>();
                services.AddMock<INotificationsService>();
                services.AddMock<ISchedulerService>();
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task An_unknown_code_leaves_the_pending_proof_and_an_unrelated_proof()
    {
        var accountId = await Account();
        var pending = await Proof(Identity);
        var unrelated = await Proof(OtherIdentity);

        var response = await Post(accountId, Identity, ObjectId.GenerateNewId().ToString());
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        (await Stored(accountId)).TeamspeakIdentities.Should().BeNull();
        (await Require(pending, "unknown code cleared the pending proof")).Value.Should().Be(Identity.ToString());
        (await Require(unrelated, "unknown code cleared an unrelated proof")).Value.Should().Be(OtherIdentity.ToString());
    }

    [Fact]
    public async Task A_code_for_another_identity_is_not_consumed_and_leaves_the_pending_proof()
    {
        var accountId = await Account();
        var presented = await Proof(OtherIdentity);
        var pending = await Proof(Identity);

        var response = await Post(accountId, Identity, presented);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        (await Stored(accountId)).TeamspeakIdentities.Should().BeNull();
        (await Require(presented, "mismatched code was deleted before the identity check")).Value.Should().Be(OtherIdentity.ToString());
        (await Require(pending, "mismatched code cleared the pending proof")).Value.Should().Be(Identity.ToString());
    }

    [Fact]
    public async Task A_matching_proof_is_consumed_and_an_unrelated_proof_remains()
    {
        var accountId = await Account();
        var matching = await Proof(Identity);
        var unrelated = await Proof(OtherIdentity);

        var response = await Post(accountId, Identity, matching);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, body);
        (await Stored(accountId)).TeamspeakIdentities.Should().Equal(Identity);
        (await Codes().Find(x => x.Id == matching).AnyAsync()).Should().BeFalse("matching proof was not consumed");
        (await Require(unrelated, "matching redemption cleared an unrelated proof")).Value.Should().Be(OtherIdentity.ToString());
    }

    [Fact]
    public async Task The_same_proof_is_redeemed_once_when_two_requests_race()
    {
        await using var host = await Start(services => services.AddSingleton<IConfirmationCodeContext, GateCodes>());
        var accountId = ObjectId.GenerateNewId().ToString();
        var proof = ObjectId.GenerateNewId().ToString();
        await host.Database.GetCollection<DomainAccount>("accounts").InsertOneAsync(new DomainAccount { Id = accountId, Email = $"{accountId}@uksf.test" });
        await host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes")
                  .InsertOneAsync(new DomainConfirmationCode { Id = proof, Value = Identity.ToString() });
        host.ClearCommands();

        var first = host.As(accountId, Permissions.Member).PostAsJsonAsync($"/accounts/{accountId}/teamspeak/{Identity}", new { code = proof });
        var second = host.As(accountId, Permissions.Member).PostAsJsonAsync($"/accounts/{accountId}/teamspeak/{Identity}", new { code = proof });
        var responses = await Task.WhenAll(first, second);
        var bodies = await Task.WhenAll(responses[0].Content.ReadAsStringAsync(), responses[1].Content.ReadAsStringAsync());
        var detail = $"{(int)responses[0].StatusCode},{(int)responses[1].StatusCode} {string.Join(" | ", bodies)}";

        (responses[0].StatusCode == HttpStatusCode.NoContent ^ responses[1].StatusCode == HttpStatusCode.NoContent).Should().BeTrue(detail);
        (responses[0].StatusCode == HttpStatusCode.BadRequest || responses[1].StatusCode == HttpStatusCode.BadRequest).Should().BeTrue(detail);
        (await host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == accountId).SingleAsync()).TeamspeakIdentities.Should().Equal(Identity);
        (await host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes").Find(x => x.Id == proof).AnyAsync()).Should().BeFalse(detail);
        host.CommandCount("update", "accounts").Should().Be(1, detail);
    }

    private async Task<string> Account()
    {
        var id = ObjectId.GenerateNewId().ToString();
        await _host.Database.GetCollection<DomainAccount>("accounts").InsertOneAsync(new DomainAccount { Id = id, Email = $"{id}@uksf.test" });
        return id;
    }

    private async Task<string> Proof(int teamspeakId)
    {
        var id = ObjectId.GenerateNewId().ToString();
        await Codes().InsertOneAsync(new DomainConfirmationCode { Id = id, Value = teamspeakId.ToString() });
        return id;
    }

    private Task<HttpResponseMessage> Post(string accountId, int teamspeakId, string code)
    {
        return _host.As(accountId, Permissions.Member).PostAsJsonAsync($"/accounts/{accountId}/teamspeak/{teamspeakId}", new { code });
    }

    private IMongoCollection<DomainConfirmationCode> Codes() => _host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes");

    private async Task<DomainConfirmationCode> Require(string id, string reason)
    {
        var code = await Codes().Find(x => x.Id == id).FirstOrDefaultAsync();
        code.Should().NotBeNull(reason);
        return code;
    }

    private Task<DomainAccount> Stored(string id) => _host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == id).SingleAsync();

    private static Task<ApiHost> Start(Action<IServiceCollection> extra = null)
    {
        return ApiHost.Start(services =>
            {
                services.AddSingleton<IConfirmationCodeService, ConfirmationCodeService>();
                services.AddSingleton<IConnectTeamspeakIdToAccountCommand, ConnectTeamspeakIdToAccountCommand>();
                services.AddMock<INotificationsService>();
                services.AddMock<ISchedulerService>();
                extra?.Invoke(services);
                if (!services.Any(service => service.ServiceType == typeof(IConfirmationCodeContext)))
                {
                    services.AddSingleton<IConfirmationCodeContext, ConfirmationCodeContext>();
                }
            }
        );
    }

    private sealed class GateCodes(UKSF.Api.Core.Context.Base.IMongoCollectionFactory factory, IEventBus bus) : ConfirmationCodeContext(factory, bus)
    {
        private readonly TaskCompletionSource _bothRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;

        public override DomainConfirmationCode GetSingle(string id)
        {
            var code = base.GetSingle(id);
            if (code is not null && Interlocked.Increment(ref _reads) == 2)
            {
                _bothRead.TrySetResult();
            }

            return code;
        }

        public override async Task Delete(DomainConfirmationCode item)
        {
            var opened = await Task.WhenAny(_bothRead.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            if (opened != _bothRead.Task)
            {
                throw new TimeoutException($"delete of {item.Id} ran before both redemptions read proof {_reads}");
            }

            await base.Delete(item);
        }
    }
}
