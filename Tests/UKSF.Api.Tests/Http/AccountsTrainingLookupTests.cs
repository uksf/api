using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Models.Domain;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class AccountsTrainingLookupTests : IAsyncLifetime
{
    private readonly string _held = ObjectId.GenerateNewId().ToString();
    private readonly string _nullTraining = ObjectId.GenerateNewId().ToString();
    private readonly string _unselected = ObjectId.GenerateNewId().ToString();
    private readonly string _trainingA = ObjectId.GenerateNewId().ToString();
    private readonly string _trainingB = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services => ApiHost.Replace(services, new Mock<IUpdateAccountTrainingCommandHandler>().Object));
        var accounts = _host.Database.GetCollection<DomainAccount>("accounts");
        await accounts.InsertManyAsync(
            [
                new DomainAccount { Id = _held, Trainings = [_trainingA, _trainingB] },
                new DomainAccount { Id = _unselected, Trainings = [_trainingA] }
            ]
        );
        await _host.Database.GetCollection<BsonDocument>("accounts")
                   .InsertOneAsync(new BsonDocument { ["_id"] = ObjectId.Parse(_nullTraining), ["trainings"] = BsonNull.Value });
        _client = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, string Body)> Lookup(params string[] ids)
    {
        _host.ClearCommands();
        var query = string.Join("&", ids.Select(id => $"ids={id}"));
        var response = await _client.GetAsync($"/accounts/training?{query}");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Returns_held_training_for_selected_accounts_only_with_one_projected_id_query()
    {
        var unknown = ObjectId.GenerateNewId().ToString();

        var (status, body) = await Lookup(_held, _nullTraining, _held, unknown);

        status.Should().Be(HttpStatusCode.OK);
        var rows = JsonDocument.Parse(body).RootElement.EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString(), x => x.GetProperty("trainings"));
        rows.Keys.Should().BeEquivalentTo(_held, _nullTraining);
        rows[_held].EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo(_trainingA, _trainingB);
        rows[_nullTraining].GetArrayLength().Should().Be(0);
        _host.CommandCount("find", "accounts").Should().Be(1);
        _host.IdBatchReads("accounts").Should().Be(1);
        _host.CommandCount("aggregate", "accounts").Should().Be(0);
    }

    [Fact]
    public async Task An_empty_batch_returns_an_empty_list_without_reading()
    {
        var (status, body) = await Lookup();

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Be("[]");
        _host.CommandCount("find", "accounts").Should().Be(0);
        _host.CommandCount("aggregate", "accounts").Should().Be(0);
    }

    [Fact]
    public async Task A_malformed_id_is_rejected_without_reading()
    {
        var (status, _) = await Lookup(_held, "not-an-object-id");

        status.Should().Be(HttpStatusCode.BadRequest);
        _host.IdBatchReads("accounts").Should().Be(0);
    }

    [Fact]
    public async Task A_batch_over_the_cap_is_rejected_and_the_cap_itself_is_served()
    {
        var atCap = Enumerable.Range(0, 200).Select(_ => ObjectId.GenerateNewId().ToString()).ToArray();

        var (overStatus, _) = await Lookup([..atCap, ObjectId.GenerateNewId().ToString()]);
        var (capStatus, capBody) = await Lookup(atCap);

        overStatus.Should().Be(HttpStatusCode.BadRequest);
        capStatus.Should().Be(HttpStatusCode.OK);
        capBody.Should().Be("[]");
    }

    [Fact]
    public async Task The_cap_counts_canonical_ids_so_a_case_variant_of_a_capped_id_is_served_once_and_distinct_ids_over_the_cap_are_not_read()
    {
        var others = Enumerable.Range(0, 199).Select(_ => ObjectId.GenerateNewId().ToString()).ToArray();
        var shouted = _held.ToUpperInvariant();

        var (status, body) = await Lookup([_held, ..others, shouted]);
        var reads = _host.IdBatchReads("accounts");
        var (overStatus, _) = await Lookup([_held, ..others, ObjectId.GenerateNewId().ToString()]);

        status.Should().Be(HttpStatusCode.OK);
        var rows = JsonDocument.Parse(body).RootElement.EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToList();
        rows.Should().Equal(_held);
        reads.Should().Be(1);
        overStatus.Should().Be(HttpStatusCode.BadRequest);
        _host.IdBatchReads("accounts").Should().Be(0);
    }

    [Fact]
    public async Task A_member_without_command_is_forbidden_from_another_members_training()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member).GetAsync($"/accounts/training?ids={_held}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_member_without_command_asking_for_a_missing_account_is_forbidden_without_reading()
    {
        _host.ClearCommands();

        var response = await _host.As(_held, Permissions.Member).GetAsync($"/accounts/training?ids={ObjectId.GenerateNewId()}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.IdBatchReads("accounts").Should().Be(0);
    }

    [Fact]
    public async Task A_member_reads_their_own_training()
    {
        var response = await _host.As(_held, Permissions.Member).GetAsync($"/accounts/training?ids={_held}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        rows.Select(x => x.GetProperty("id").GetString()).Should().Equal(_held);
        rows[0].GetProperty("trainings").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo(_trainingA, _trainingB);
    }

    [Fact]
    public async Task A_member_asking_for_their_own_and_another_members_training_is_forbidden_without_reading()
    {
        _host.ClearCommands();

        var response = await _host.As(_held, Permissions.Member).GetAsync($"/accounts/training?ids={_held}&ids={_unselected}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _host.IdBatchReads("accounts").Should().Be(0);
    }

    [Fact]
    public async Task A_member_without_command_cannot_update_training()
    {
        var client = _host.As(_held, Permissions.Member);

        var put = await client.PutAsync($"/accounts/{_held}/training", JsonContent.Create(new[] { _trainingA }));
        var patch = await client.PatchAsync("/accounts/training", JsonContent.Create(new { }));

        put.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        patch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
